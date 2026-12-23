import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { DatabaseSync } from "node:sqlite";
import worker, { observe, parseOffer } from "../worker/index.js";

const now = 1_800_000_000_000;
let clock = now;
Date.now = () => clock;
const id = number => number.toString(16).padStart(32, "0");
const steam = number => (76561202255232300n + BigInt(number)).toString();
const build = "A".repeat(64);
const offer = (number, milliseconds = 0) => `1|${id(number)}|${id(number + 100)}|${steam(number)}|${build}|us|${milliseconds}|0|0`;
const parts = result => result.split("|");
const database = new DatabaseSync(":memory:");
database.exec(await readFile(new URL("../drizzle/0000_queue.sql", import.meta.url), "utf8"));
database.exec(await readFile(new URL("../drizzle/0001_presence.sql", import.meta.url), "utf8"));
const env = {
    DB: { prepare: sql => ({
        bind: (...args) => ({
            first: async () => database.prepare(sql).get(...args),
            all: async () => ({ results: database.prepare(sql).all(...args) }),
            run: async () => ({ meta: { changes: database.prepare(sql).run(...args).changes } })
        })
    }) }
};
const request = body => worker.fetch(new Request("https://coordinator.test/rivals/v1/queue", { method: "POST", body }), env);
const send = async body => {
    const response = await request(body);
    assert.equal(response.status, 200);
    assert.equal(response.headers.get("cache-control"), "no-store");
    return parts(await response.text());
};

assert.equal((await worker.fetch(new Request("https://coordinator.test/healthz"), env)).status, 200);
assert.equal((await request("X".repeat(321))).status, 400);
assert.equal((await request("malformed")).status, 400);
assert.equal((await send(offer(1)))[1], "0");
assert.deepEqual((await send(offer(2))).slice(1, 4), ["1", "0", id(0)]);
assert.equal((await send(offer(3).replace("|us|", "|eu|")))[1], "0");
assert.equal((await send(offer(1, 10_000)))[1], "1");
assert.deepEqual((await send(offer(2, 10_000))).slice(1), ["2", steam(1), id(1), "0", "0"]);
assert.deepEqual((await send(offer(1, 9_000).replace(/\|0\|0$/, "|1|0"))).slice(1),
    ["2", steam(2), id(2), "1", "1"]);
assert.deepEqual((await send(offer(2, 9_000))).slice(1), ["2", steam(1), id(1), "0", "1"]);
assert.equal((await send(offer(1).replace(id(101), id(999)).replace(/0$/, "1")))[1], "4");
assert.equal((await send(offer(1).replace(/0$/, "1")))[1], "3");
assert.equal((await send(offer(2)))[1], "3");
const stored = database.prepare("SELECT body FROM rivals_queue WHERE bucket = 'A'").get().body;
assert(!stored.includes(id(101)), "Do not persist raw withdrawal leases");
assert(!stored.includes(id(102)), "Do not persist raw withdrawal leases");

const parallel = [11, 12, 13, 14, 15].map(number => offer(number, 10_000));
await Promise.all(parallel.map(send));
const replies = await Promise.all(parallel.map(send));
const paired = replies.filter(reply => reply[1] === "2");
assert.equal(paired.length, 4);
assert.equal(new Set(paired.map(reply => reply[2])).size, 4);
assert.equal(paired.filter(reply => reply[4] === "1").length, 2);

const initial = { entries: [], order: 0 };
const open = parseOffer(offer(51, 10_000));
const first = observe(initial, open, now);
const again = observe(first, open, now + 9000);
assert.equal(again.entries[0].until, now + 10_000);
const expired = observe(again, parseOffer(offer(52, 10_000)), now + 10_000);
assert.equal(parts(expired.response)[1], "0");
assert.equal(parts(observe(expired, open, now + 10_001).response)[1], "3");
assert.equal(parts(observe(expired, parseOffer(offer(53).replace(build, "B".repeat(64))), now + 10_002).response)[1], "0");
console.log("PASS Public worker: HTTP wire, SQLite persistence, mod and region separation, FIFO, concurrent claims, expiry and cancellation");

const populationStart = now + 30_000;
clock = populationStart;
const populationRequest = body => worker.fetch(new Request("https://coordinator.test/rivals/v1/population", { method: "POST", body }), env);
const population = async (session = 0, publish = 0, region = "us", own = 0, mods = build) => {
    const response = await populationRequest(`1|${mods}|${id(session)}|${publish}|${region}|${id(own)}`);
    assert.equal(response.status, 200);
    assert.equal(response.headers.get("cache-control"), "no-store");
    return parts(await response.text());
};
const otherBuild = `A${"B".repeat(63)}`;
assert.equal((await populationRequest(`1|${build}|${id(0)}|1|us|${id(0)}`)).status, 400);
assert.equal((await populationRequest("X".repeat(321))).status, 400);
assert.deepEqual(await population(61, 1, ""), ["1", "-1", "0"]);
assert.deepEqual(await population(62, 1, "eu"), ["1", "0", "1"]);
assert.deepEqual(await population(63, 1, "us", 0, otherBuild), ["1", "0", "0"]);
await send(offer(61, 60_000));
await send(offer(62));
await send(offer(63, 10_000).replace("|us|", "|eu|"));
await send(offer(64, 10_000).replace(build, otherBuild));
await send(offer(65, 10_000).replace("|us|", "|asia|"));
assert.deepEqual(await population(61), ["1", "1", "1"]);
assert.deepEqual(await population(61, 0, "us", 61), ["1", "0", "1"]);
assert.deepEqual(await population(0, 0, "asia"), ["1", "1", "2"]);
await send(offer(65).replace("|us|", "|asia|").replace(/0$/, "1"));
assert.deepEqual(await population(0, 0, "asia"), ["1", "0", "2"]);
clock += 5_000;
assert.deepEqual(await population(62, 1, "eu"), ["1", "1", "1"]);
await send(offer(62, 10_000));
assert.deepEqual(await population(61), ["1", "0", "1"]);
clock += 5_000;
assert.deepEqual(await population(61, 0, "eu"), ["1", "0", "1"]);
await send(offer(66, 60_000));
assert.deepEqual(await population(61), ["1", "1", "1"]);
clock += 12_000;
assert.deepEqual(await population(), ["1", "0", "2"]);
clock = populationStart + 30_000;
assert.deepEqual(await population(), ["1", "0", "1"]);
clock = populationStart + 35_000;
assert.deepEqual(await population(), ["1", "0", "0"]);
console.log("PASS Public worker population: exact loadout, regional queue, self exclusion, reservations, cancellation, heartbeat expiry and read-only views");

clock += 20_000;
const rules = `R${"A".repeat(64)}`;
const shared = `P${"B".repeat(64)}`;
const extra = `P${"C".repeat(64)}`;
const missing = `P${"D".repeat(64)}`;
const loadout = (...tokens) => [rules, ...tokens].sort().join(",");
const queueWithLoadout = (number, fingerprint, inventory, region = "us", milliseconds = 0) =>
    worker.fetch(new Request("https://coordinator.test/rivals/v1/queue", { method: "POST",
        body: offer(number, milliseconds).replace(build, fingerprint).replace("|us|", `|${region}|`),
        headers: { "X-Rivals-Loadout": inventory } }), env);
const compare = async () => {
    const response = await worker.fetch(new Request("https://coordinator.test/rivals/v1/population", {
        method: "POST", body: `1|${build}|${id(0)}|0|us|${id(0)}`,
        headers: { "X-Rivals-Loadout": loadout(shared, extra) }
    }), env);
    assert.equal(response.status, 200);
    return await response.text();
};
await queueWithLoadout(72, "B".repeat(64), loadout(shared, missing));
await queueWithLoadout(73, "C".repeat(64), loadout(shared), "eu");
assert.equal(await compare(), "1|0|0");
await queueWithLoadout(74, "D".repeat(64), loadout(shared));
assert.equal(await compare(), `1|0|0|${extra}`);
await queueWithLoadout(75, build, loadout(shared, extra));
assert.equal(await compare(), "1|0|0", "A compatible crew waiting to launch suppresses the warning.");
assert.equal((await send(offer(75, 20_000)))[1], "0", "Loadout hints must never change pairing.");
assert.equal(await compare(), "1|1|0");
console.log("PASS Public worker loadout comparison: viewer extras only, other regions excluded and a compatible crew suppresses the notice");

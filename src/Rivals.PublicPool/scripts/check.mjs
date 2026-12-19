import assert from "node:assert/strict";
import { readFile } from "node:fs/promises";
import { DatabaseSync } from "node:sqlite";
import worker, { observe, parseOffer } from "../worker/index.js";

const now = 1_800_000_000_000;
const id = number => number.toString(16).padStart(32, "0");
const steam = number => (76561202255232300n + BigInt(number)).toString();
const build = "A".repeat(64);
const offer = (number, milliseconds = 0) => `1|${id(number)}|${id(number + 100)}|${steam(number)}|${build}|us|${milliseconds}|0|0`;
const parts = result => result.split("|");
const database = new DatabaseSync(":memory:");
database.exec(await readFile(new URL("../drizzle/0000_queue.sql", import.meta.url), "utf8"));
const env = {
    DB: { prepare: sql => ({
        bind: (...args) => ({
            first: async () => database.prepare(sql).get(...args),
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

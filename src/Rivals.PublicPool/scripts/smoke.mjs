import assert from "node:assert/strict";
import { randomBytes, randomUUID } from "node:crypto";

const origin = new URL(process.argv[2]);
assert.equal(origin.protocol, "https:");
assert.equal(origin.pathname, "/");
const health = await fetch(new URL("/healthz", origin), { signal: AbortSignal.timeout(8000), redirect: "error" });
assert.equal(health.status, 200);
assert.equal(await health.text(), "Rivals pool v1 ready");
const url = new URL("/rivals/v1/queue", origin);
const token = () => randomUUID().replaceAll("-", "");
const fingerprint = randomBytes(32).toString("hex");
const a = { id: token(), lease: token(), steam: "76561202255233023", fingerprint };
const b = { id: token(), lease: token(), steam: "76561202255233022", fingerprint };
const other = { id: token(), lease: token(), steam: "76561202255233021", fingerprint: randomBytes(32).toString("hex") };

async function send(ticket, queue = 0, listening = false, cancel = false) {
    const body = ["1", ticket.id, ticket.lease, ticket.steam, ticket.fingerprint, "us", queue, Number(listening), Number(cancel)].join("|");
    const response = await fetch(url, { method: "POST", body, signal: AbortSignal.timeout(8000), redirect: "error" });
    assert.equal(response.status, 200);
    assert.equal(response.headers.get("cache-control"), "no-store");
    return (await response.text()).split("|");
}

try {
    assert.deepEqual((await send(a)).slice(1, 3), ["0", "0"]);
    assert.deepEqual((await send(b)).slice(1, 3), ["1", "0"]);
    assert.deepEqual((await send(other, 10_000)).slice(1, 3), ["0", "0"]);
    assert.deepEqual((await send(a, 10_000)).slice(1, 3), ["1", "0"]);
    assert.deepEqual((await send(b, 10_000)).slice(1), ["2", a.steam, a.id, "0", "0"]);
    assert.deepEqual((await send(a, 10_000, true)).slice(1), ["2", b.steam, b.id, "1", "1"]);
    assert.deepEqual((await send(b, 10_000)).slice(1), ["2", a.steam, a.id, "0", "1"]);
    assert.equal((await send(a, 0, false, true))[1], "3");
    assert.equal((await send(b))[1], "3");
    console.log("PASS Hosted HTTPS pool: anonymous health, passive discovery, identical mod match, mismatched mod isolation, host priority and cancellation");
} finally {
    await Promise.allSettled([a, b, other].map(ticket => send(ticket, 0, false, true)));
}

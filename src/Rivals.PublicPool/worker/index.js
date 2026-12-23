const protocol = "1";
const route = "/rivals/v1/queue";
const populationRoute = "/rivals/v1/population";
const heartbeat = 12_000;
const presenceLifetime = 30_000;
const capacity = 96;
const bodyLimit = 320;
const uuid = /^[0-9a-f]{32}$/;
const empty = "0".repeat(32);
const digest = /^[0-9A-Fa-f]{64}$/;
const regionName = /^[a-zA-Z0-9-]{1,30}$/;
const loadoutHeader = "x-rivals-loadout";
const loadoutToken = /^[FPR][0-9A-F]{64}$/;
const loadoutLimit = 192 * 66 - 1;
const encoder = new TextEncoder();
const waiting = 0, compatible = 1, reserved = 2, ended = 3, rejected = 4;

export function parseOffer(body) {
    const fields = body.split("|");
    if (fields.length !== 9) return null;
    const [version, id, lease, steam, mods, region, milliseconds, listening, cancel] = fields;
    if (version !== protocol || !uuid.test(id) || id === empty || !uuid.test(lease) || lease === empty || id === lease ||
        !/^\d{1,17}$/.test(steam) || BigInt(steam) < 76561197960265729n || BigInt(steam) > 76561202255233023n ||
        !digest.test(mods) || !regionName.test(region) || !/^\d{1,6}$/.test(milliseconds) ||
        Number(milliseconds) > 600_000 || !/^[01]$/.test(listening) || !/^[01]$/.test(cancel) ||
        (listening === "1" && Number(milliseconds) === 0)) return null;
    return { id, lease, steam: BigInt(steam).toString(), mods: mods.toUpperCase(), region,
        milliseconds: Number(milliseconds), listening: listening === "1", cancel: cancel === "1" };
}

function reply(status, peer = null, host = false, listening = false) {
    return [protocol, status, peer?.steam ?? "0", peer?.id ?? empty, Number(host), Number(listening)].join("|");
}

function end(entries, entry, now) {
    entry.forget = now + heartbeat;
    const peer = entries.get(entry.peer);
    if (peer) peer.forget = entry.forget;
}

function canPair(a, b) {
    return a !== b && a.steam !== b.steam && a.mods === b.mods && a.region === b.region && !b.forget && !b.peer;
}

function parseLoadout(value) {
    if (!value || value.length > loadoutLimit) return null;
    const tokens = value.split(",");
    if (tokens.filter(token => token[0] === "R").length !== 1 ||
        !tokens.every((token, i) => loadoutToken.test(token) && (!i || tokens[i - 1] < token))) return null;
    return tokens;
}

function extraMods(viewer, candidates) {
    const own = new Set(viewer);
    let closest;
    for (const entry of candidates) {
        const required = parseLoadout(entry.loadout);
        if (!required || required.length >= own.size || !required.every(token => own.has(token))) continue;
        if (!closest || required.length > closest.length ||
            (required.length === closest.length && required.join(",") < closest.join(","))) closest = required;
    }
    if (!closest) return "";
    const existing = new Set(closest);
    return viewer.filter(token => !existing.has(token)).join(",");
}

function parsePopulation(body) {
    const fields = body.split("|");
    if (fields.length !== 6) return null;
    const [version, mods, session, publish, region, ownOffer] = fields;
    if (version !== protocol || !digest.test(mods) || mods !== mods.toUpperCase() || !uuid.test(session) ||
        !/^[01]$/.test(publish) || (publish === "1" && session === empty) || !uuid.test(ownOffer) ||
        (region ? !regionName.test(region) : ownOffer !== empty)) return null;
    return { mods, session, publish: publish === "1", region, ownOffer };
}

async function population(db, query, now) {
    if (query.publish) {
        await db.prepare("DELETE FROM rivals_presence WHERE expires <= ?").bind(now).run();
        await db.prepare(`INSERT INTO rivals_presence(session, mods, expires) VALUES (?, ?, ?)
            ON CONFLICT(session) DO UPDATE SET mods = excluded.mods, expires = excluded.expires
            WHERE excluded.expires >= rivals_presence.expires`).bind(
            query.session, query.mods, now + presenceLifetime).run();
    }
    const { playing } = await db.prepare(`SELECT COUNT(*) AS playing FROM rivals_presence
        WHERE mods = ? AND expires > ? AND session <> ?`).bind(query.mods, now, query.session).first();
    let eligible = -1;
    let extras = "";
    if (query.region) {
        const stored = await db.prepare("SELECT body FROM rivals_queue WHERE bucket = ? AND expires > ?")
            .bind(query.mods[0], now).first();
        const available = entry => entry.id !== query.ownOffer && entry.region === query.region &&
            !entry.forget && !entry.peer && (!entry.until || entry.until > now) && entry.seen + heartbeat > now;
        const bucket = stored ? JSON.parse(stored.body).entries.filter(available) : [];
        const matching = bucket.filter(entry => entry.mods === query.mods);
        eligible = matching.filter(entry => !!entry.until).length;
        if (!matching.length && query.loadout) {
            const { results } = await db.prepare("SELECT body FROM rivals_queue WHERE bucket <> ? AND expires > ?")
                .bind(query.mods[0], now).all();
            const others = results.flatMap(row => JSON.parse(row.body).entries.filter(available));
            extras = extraMods(query.loadout, bucket.concat(others));
        }
    }
    return [protocol, eligible, playing, ...(extras ? [extras] : [])].join("|");
}

export function observe(state, offer, now) {
    const entries = new Map(state.entries.map(entry => [entry.id, entry]));
    for (const [id, entry] of entries) if (entry.forget && entry.forget <= now) entries.delete(id);
    for (const entry of entries.values()) {
        if (!entry.forget && (entry.seen + heartbeat <= now || (entry.until && entry.until <= now))) end(entries, entry, now);
    }
    const result = response => ({ response, entries: [...entries.values()], order: state.order });
    let entry = entries.get(offer.id);
    if (!entry) {
        if (entries.size >= capacity || (!offer.cancel && (offer.listening ||
            [...entries.values()].some(other => !other.forget && other.steam === offer.steam)))) return result(reply(rejected));
        entry = { id: offer.id, lease: offer.lease, steam: offer.steam, mods: offer.mods, region: offer.region,
            seen: now, until: 0, forget: 0, order: 0, peer: "", listening: false };
        entries.set(offer.id, entry);
    }
    if (entry.lease !== offer.lease || entry.steam !== offer.steam || entry.mods !== offer.mods || entry.region !== offer.region)
        return result(reply(rejected));
    if (entry.forget) return result(reply(ended));
    if (offer.cancel) {
        end(entries, entry, now);
        return result(reply(ended));
    }
    const guest = entries.get(entry.peer);
    if (offer.listening && (!guest || entry.order >= guest.order)) return result(reply(rejected));
    entry.seen = now;
    if (offer.loadout && !entry.loadout) entry.loadout = offer.loadout;
    entry.listening ||= offer.listening;
    if (offer.milliseconds && !entry.until) {
        entry.until = now + offer.milliseconds;
        entry.order = ++state.order;
    }
    const candidates = [...entries.values()].filter(other => canPair(entry, other));
    if (entry.until && !entry.peer) {
        const available = candidates.filter(other => other.until).sort((a, b) => a.order - b.order)[0];
        if (available) {
            available.peer = entry.id;
            entry.peer = available.id;
        }
    }
    const peer = entries.get(entry.peer);
    if (peer) {
        const host = entry.order < peer.order;
        return result(reply(reserved, peer, host, host ? entry.listening : peer.listening));
    }
    return result(reply(candidates.length ? compatible : waiting));
}

async function readBody(request) {
    if (Number(request.headers.get("content-length")) > bodyLimit || !request.body) return null;
    const buffer = new Uint8Array(bodyLimit);
    const reader = request.body.getReader();
    let length = 0;
    try {
        for (;;) {
            const { done, value } = await reader.read();
            if (done) return new TextDecoder("utf-8", { fatal: true }).decode(buffer.subarray(0, length));
            if (length + value.length > bodyLimit) {
                await reader.cancel();
                return null;
            }
            buffer.set(value, length);
            length += value.length;
        }
    } catch {
        return null;
    } finally {
        reader.releaseLock();
    }
}

async function update(db, offer) {
    const now = Date.now();
    const bucket = offer.mods[0];
    for (let attempt = 0; attempt < 5; attempt++) {
        const stored = await db.prepare("SELECT version, expires, body FROM rivals_queue WHERE bucket = ?")
            .bind(bucket).first();
        const fresh = stored && stored.expires > now;
        const next = observe(fresh ? JSON.parse(stored.body) : { order: 0, entries: [] }, offer, now);
        const expires = Math.max(now, ...next.entries.map(entry => entry.forget ||
            Math.min(entry.until || Infinity, entry.seen + heartbeat))) + heartbeat;
        const version = crypto.randomUUID();
        const body = JSON.stringify({ order: next.order, entries: next.entries });
        const updated = stored
            ? await db.prepare("UPDATE rivals_queue SET version = ?, expires = ?, body = ? WHERE bucket = ? AND version = ?")
                .bind(version, expires, body, bucket, stored.version).run()
            : await db.prepare("INSERT OR IGNORE INTO rivals_queue(bucket, version, expires, body) VALUES (?, ?, ?, ?)")
                .bind(bucket, version, expires, body).run();
        if (updated.meta.changes === 1) return next.response;
    }
    return null;
}

function text(body, status = 200) {
    return new Response(body, { status, headers: { "content-type": "text/plain; charset=utf-8", "cache-control": "no-store" } });
}

// Limit bursts before they reach shared storage. The database separately caps each bucket.
const windows = new Map();
let lastSweep = 0;
function allows(ip, now) {
    if (!ip) return true;
    if (now - lastSweep >= 3_000) {
        for (const [key, window] of windows) if (window.until <= now) windows.delete(key);
        lastSweep = now;
    }
    let window = windows.get(ip);
    if (!window || window.until <= now) {
        if (windows.size >= 1024) return false;
        window = { used: 0, until: now + 3_000 };
        windows.set(ip, window);
    }
    return ++window.used <= 45;
}

export default {
    async fetch(request, env) {
        const path = new URL(request.url).pathname;
        if (path !== "/healthz" && path !== route && path !== populationRoute)
            return text("R.E.P.O Rivals matchmaking", path === "/" ? 200 : 404);
        if (request.method !== (path === "/healthz" ? "GET" : "POST"))
            return text("Method unavailable", 405);
        if (!allows(request.headers.get("cf-connecting-ip"), Date.now())) return text("Retry shortly", 429);
        try {
            if (path === "/healthz") {
                const now = Date.now();
                await env.DB.prepare("DELETE FROM rivals_queue WHERE expires <= ?").bind(now).run();
                await env.DB.prepare("DELETE FROM rivals_presence WHERE expires <= ?").bind(now).run();
                return text("Rivals pool v1 ready");
            }
            const body = await readBody(request);
            if (path === populationRoute) {
                const query = body === null ? null : parsePopulation(body);
                if (query) query.loadout = parseLoadout(request.headers.get(loadoutHeader));
                return query ? text(await population(env.DB, query, Date.now())) : text("Malformed population request", 400);
            }
            const offer = body === null ? null : parseOffer(body);
            if (!offer) return text("Malformed offer", 400);
            const comparison = parseLoadout(request.headers.get(loadoutHeader));
            if (comparison) offer.loadout = comparison.join(",");
            const hash = await crypto.subtle.digest("SHA-256", encoder.encode(offer.lease));
            offer.lease = Array.from(new Uint8Array(hash), byte => byte.toString(16).padStart(2, "0")).join("");
            const response = await update(env.DB, offer);
            return response === null ? text("Retry shortly", 503) : text(response);
        } catch {
            return text("Pool temporarily unavailable", 503);
        }
    }
};

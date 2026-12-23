CREATE TABLE IF NOT EXISTS rivals_presence (
    session TEXT PRIMARY KEY,
    mods TEXT NOT NULL,
    expires INTEGER NOT NULL
);

CREATE INDEX IF NOT EXISTS rivals_presence_loadout ON rivals_presence(mods, expires);
CREATE INDEX IF NOT EXISTS rivals_presence_expiry ON rivals_presence(expires);

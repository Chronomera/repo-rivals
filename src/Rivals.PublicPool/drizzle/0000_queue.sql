CREATE TABLE IF NOT EXISTS rivals_queue (
    bucket TEXT PRIMARY KEY,
    version TEXT NOT NULL,
    expires INTEGER NOT NULL,
    body TEXT NOT NULL
);

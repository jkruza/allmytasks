-- IF NOT EXISTS because a test rewinds schema_info to re-run the later migrations on a finished database.
-- The occurrence of a repeating event a pending change applies to: the original start of that occurrence (ISO 8601, round-trip).
-- A change to a whole item (every change before this) has no row here. A separate table, because SQLite cannot add a column
-- only if it is missing.
CREATE TABLE IF NOT EXISTS pending_change_occurrence (
    id            TEXT NOT NULL PRIMARY KEY REFERENCES pending_changes (id) ON DELETE CASCADE,
    recurrence_id TEXT NOT NULL
);

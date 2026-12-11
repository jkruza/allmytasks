-- IF NOT EXISTS because a test rewinds schema_info to re-run the later migrations on a finished database.
-- What a pending change carries beyond the task or event it applies to: the new due date or event time (payload) and the
-- version of the item the user saw (base_version, for conflict detection). Complete and reopen have no row here.
-- A separate table, because SQLite cannot add a column only if it is missing.
CREATE TABLE IF NOT EXISTS pending_change_data (
    id           TEXT NOT NULL PRIMARY KEY REFERENCES pending_changes (id) ON DELETE CASCADE,
    payload      TEXT NULL,
    base_version TEXT NULL
);

using Microsoft.Data.Sqlite;

namespace GateSight.Storage.Sqlite;

public static class SchemaInitializer
{
    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS plate_policies (
            plate             TEXT    PRIMARY KEY,
            access_rule       TEXT    NOT NULL,
            vehicle_type      TEXT    NOT NULL DEFAULT 'Standard',
            owner_label       TEXT    NULL,
            valid_until_utc   TEXT    NULL,
            version           INTEGER NOT NULL DEFAULT 1,
            updated_at_utc    TEXT    NOT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_plate_policies_rule
            ON plate_policies (access_rule);

        CREATE TABLE IF NOT EXISTS gate_passages (
            passage_id         TEXT    PRIMARY KEY,
            gate_id            TEXT    NOT NULL,
            plate              TEXT    NOT NULL,
            plate_format       TEXT    NOT NULL,
            vehicle_type       TEXT    NOT NULL,
            decision           TEXT    NOT NULL,
            confidence         REAL    NOT NULL,
            votes_count        INTEGER NOT NULL,
            offline_mode       INTEGER NOT NULL DEFAULT 0,
            preprocess_ms      REAL    NOT NULL,
            detect_ms          REAL    NOT NULL,
            ocr_ms             REAL    NOT NULL,
            decision_ms        REAL    NOT NULL,
            total_latency_ms   REAL    NOT NULL,
            captured_at_utc    TEXT    NOT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_gate_passages_captured_at
            ON gate_passages (captured_at_utc DESC);

        CREATE INDEX IF NOT EXISTS ix_gate_passages_plate
            ON gate_passages (plate, captured_at_utc DESC);

        CREATE TABLE IF NOT EXISTS outbox_events (
            event_id           TEXT    PRIMARY KEY,
            idempotency_key    TEXT    NOT NULL UNIQUE,
            event_type         TEXT    NOT NULL,
            payload_json       TEXT    NOT NULL,
            status             TEXT    NOT NULL DEFAULT 'Pending',
            attempt_count      INTEGER NOT NULL DEFAULT 0,
            max_attempts       INTEGER NOT NULL DEFAULT 10,
            next_attempt_utc   TEXT    NOT NULL,
            last_error         TEXT    NULL,
            created_at_utc     TEXT    NOT NULL,
            sent_at_utc        TEXT    NULL
        );

        CREATE INDEX IF NOT EXISTS ix_outbox_events_pending
            ON outbox_events (status, next_attempt_utc)
            WHERE status = 'Pending';
        """;

    public static async Task InitializeAsync(SqliteConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = SchemaSql;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

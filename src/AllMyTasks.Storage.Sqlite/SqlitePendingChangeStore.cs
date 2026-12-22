using System.Globalization;
using AllMyTasks.Core.Changes;
using AllMyTasks.Core.Model;
using Microsoft.Data.Sqlite;

namespace AllMyTasks.Storage.Sqlite;

/// <summary>The queue of unsent changes in the <c>pending_changes</c> table.</summary>
public sealed class SqlitePendingChangeStore(SqliteDatabase database) : IPendingChangeStore
{
    public async Task<IReadOnlyList<PendingChange>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT c.id, c.source_id, c.collection_id, c.item_id, c.kind, c.created_at, c.attempts, c.state, c.error, d.payload, d.base_version, o.recurrence_id
            FROM pending_changes c LEFT JOIN pending_change_data d ON d.id = c.id LEFT JOIN pending_change_occurrence o ON o.id = c.id
            ORDER BY c.created_at, c.rowid;
            """;
        var result = new List<PendingChange>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new PendingChange(
                Guid.Parse(reader.GetString(0), CultureInfo.InvariantCulture),
                new ItemKey(
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(11) ? null : DateTimeOffset.Parse(reader.GetString(11), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)),
                (PendingKind)reader.GetInt32(4),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(5)),
                reader.GetInt32(6),
                (PendingState)reader.GetInt32(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10)));
        }

        return result;
    }

    public async Task SaveAsync(PendingChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO pending_changes (id, source_id, collection_id, item_id, kind, created_at, attempts, state, error)
            VALUES ($id, $s, $c, $i, $kind, $at, $attempts, $state, $error)
            ON CONFLICT (id) DO UPDATE SET kind = excluded.kind, attempts = excluded.attempts, state = excluded.state, error = excluded.error;
            """;
        command.Parameters.AddWithValue("$id", change.Id.ToString("D"));
        command.Parameters.AddWithValue("$s", change.Key.SourceId);
        command.Parameters.AddWithValue("$c", change.Key.CollectionId);
        command.Parameters.AddWithValue("$i", change.Key.ItemId);
        command.Parameters.AddWithValue("$kind", (int)change.Kind);
        command.Parameters.AddWithValue("$at", change.CreatedAt.ToUnixTimeMilliseconds());
        command.Parameters.AddWithValue("$attempts", change.Attempts);
        command.Parameters.AddWithValue("$state", (int)change.State);
        command.Parameters.AddWithValue("$error", (object?)change.Error ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await using var data = connection.CreateCommand();
        data.Transaction = transaction;
        data.CommandText = change.Payload is null && change.BaseVersion is null
            ? "DELETE FROM pending_change_data WHERE id = $id;"
            : """
                INSERT INTO pending_change_data (id, payload, base_version) VALUES ($id, $payload, $base)
                ON CONFLICT (id) DO UPDATE SET payload = excluded.payload, base_version = excluded.base_version;
                """;
        data.Parameters.AddWithValue("$id", change.Id.ToString("D"));
        if (change.Payload is not null || change.BaseVersion is not null)
        {
            data.Parameters.AddWithValue("$payload", (object?)change.Payload ?? DBNull.Value);
            data.Parameters.AddWithValue("$base", (object?)change.BaseVersion ?? DBNull.Value);
        }

        await data.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await using var occurrence = connection.CreateCommand();
        occurrence.Transaction = transaction;
        occurrence.CommandText = change.Key.RecurrenceId is null
            ? "DELETE FROM pending_change_occurrence WHERE id = $id;"
            : """
                INSERT INTO pending_change_occurrence (id, recurrence_id) VALUES ($id, $rid)
                ON CONFLICT (id) DO UPDATE SET recurrence_id = excluded.recurrence_id;
                """;
        occurrence.Parameters.AddWithValue("$id", change.Id.ToString("D"));
        if (change.Key.RecurrenceId is { } recurrenceId)
        {
            occurrence.Parameters.AddWithValue("$rid", recurrenceId.ToString("O", CultureInfo.InvariantCulture));
        }

        await occurrence.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM pending_change_occurrence WHERE id = $id; DELETE FROM pending_change_data WHERE id = $id; DELETE FROM pending_changes WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id.ToString("D"));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

using System.Globalization;
using Microsoft.Data.Sqlite;

namespace ZoomCheck.Vision.Audit;

/// <summary>
/// Append-only audit table in the ZoomCheck database. Triggers reject UPDATE and DELETE, so
/// the application cannot rewrite history; only removing the database file clears it.
/// </summary>
public sealed class SqliteVisionAuditStore : IVisionAuditStore
{
    private readonly string _connectionString;
    private readonly SemaphoreSlim _initialize = new(1, 1);
    private bool _initialized;

    public SqliteVisionAuditStore(string databasePath)
    {
        var fullPath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }
        _connectionString = new SqliteConnectionStringBuilder { DataSource = fullPath, Pooling = false }.ToString();
    }

    public async Task AppendAsync(VisionAuditEntry entry, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO vision_audit (at, session_id, meeting_id, event, person_id, person_name, label, confidence,
                                      rule, mode, message, operator_action, model, prompt_version, detail)
            VALUES ($at, $session, $meeting, $event, $person, $name, $label, $confidence,
                    $rule, $mode, $message, $operator, $model, $prompt, $detail);
            """;
        command.Parameters.AddWithValue("$at", entry.At.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$session", entry.SessionId);
        command.Parameters.AddWithValue("$meeting", entry.MeetingId);
        command.Parameters.AddWithValue("$event", entry.Event);
        command.Parameters.AddWithValue("$person", (object?)entry.PersonId ?? DBNull.Value);
        command.Parameters.AddWithValue("$name", (object?)entry.Name ?? DBNull.Value);
        command.Parameters.AddWithValue("$label", (object?)entry.Label ?? DBNull.Value);
        command.Parameters.AddWithValue("$confidence", (object?)entry.Confidence ?? DBNull.Value);
        command.Parameters.AddWithValue("$rule", (object?)entry.Rule ?? DBNull.Value);
        command.Parameters.AddWithValue("$mode", (object?)entry.Mode ?? DBNull.Value);
        command.Parameters.AddWithValue("$message", (object?)entry.Message ?? DBNull.Value);
        command.Parameters.AddWithValue("$operator", (object?)entry.OperatorAction ?? DBNull.Value);
        command.Parameters.AddWithValue("$model", (object?)entry.Model ?? DBNull.Value);
        command.Parameters.AddWithValue("$prompt", (object?)entry.PromptVersion ?? DBNull.Value);
        command.Parameters.AddWithValue("$detail", (object?)entry.Detail ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<VisionAuditEntry>> ListAsync(int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, at, session_id, meeting_id, event, person_id, person_name, label, confidence,
                   rule, mode, message, operator_action, model, prompt_version, detail
            FROM vision_audit ORDER BY id DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        var rows = new List<VisionAuditEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new VisionAuditEntry(
                DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                Text(5), Text(6), Text(7),
                reader.IsDBNull(8) ? null : reader.GetDouble(8),
                Text(9), Text(10), Text(11), Text(12), Text(13), Text(14), Text(15))
            {
                Id = reader.GetInt64(0),
            });
        }
        return rows;

        string? Text(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);
        if (_initialized)
        {
            return connection;
        }

        await _initialize.WaitAsync(cancellationToken);
        try
        {
            if (!_initialized)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE IF NOT EXISTS vision_audit (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        at TEXT NOT NULL,
                        session_id TEXT NOT NULL,
                        meeting_id TEXT NOT NULL,
                        event TEXT NOT NULL,
                        person_id TEXT NULL,
                        person_name TEXT NULL,
                        label TEXT NULL,
                        confidence REAL NULL,
                        rule TEXT NULL,
                        mode TEXT NULL,
                        message TEXT NULL,
                        operator_action TEXT NULL,
                        model TEXT NULL,
                        prompt_version TEXT NULL,
                        detail TEXT NULL
                    );
                    CREATE TRIGGER IF NOT EXISTS vision_audit_no_update BEFORE UPDATE ON vision_audit
                    BEGIN SELECT RAISE(ABORT, 'vision_audit is append-only'); END;
                    CREATE TRIGGER IF NOT EXISTS vision_audit_no_delete BEFORE DELETE ON vision_audit
                    BEGIN SELECT RAISE(ABORT, 'vision_audit is append-only'); END;
                    """;
                await command.ExecuteNonQueryAsync(cancellationToken);
                _initialized = true;
            }
        }
        finally
        {
            _initialize.Release();
        }
        return connection;
    }
}

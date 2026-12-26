using Npgsql;

namespace Radar.Alerts;

public sealed record Alert(long Id, string Email, string Query, DateTimeOffset CreatedAt, DateTimeOffset? ConfirmedAt, long? LastRunId);

public enum CreateOutcome
{
    /// <summary>A new alert, or an unconfirmed one with a fresh confirmation token: send the email.</summary>
    SendConfirmation,

    /// <summary>The alert exists and is confirmed, or a confirmation was sent a moment ago: send nothing.</summary>
    NothingToSend,

    TooManyAlerts,
}

/// <summary>Reads and writes alerts and their deliveries in PostgreSQL.</summary>
public sealed class AlertStore(NpgsqlDataSource dataSource, AlertOptions options, TimeProvider time)
{
    private const string Columns = "id, email, query, created_at, confirmed_at, last_run_id";

    /// <summary>
    /// Saves an unconfirmed alert, or refreshes the token of an unconfirmed one for the same address
    /// and search. The answer to the visitor is the same either way, so it doesn't reveal which
    /// addresses already have alerts.
    /// </summary>
    public async Task<(CreateOutcome Outcome, long AlertId, string? Token)> CreateAsync(string email, string query, CancellationToken cancellationToken)
    {
        var (token, hash) = AlertTokens.NewConfirmation();
        var now = time.GetUtcNow();
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        // Serialise the alerts of one address, so the limit below holds under concurrent requests.
        await using (var advisory = new NpgsqlCommand("SELECT pg_advisory_xact_lock(hashtext(@email))", connection, transaction))
        {
            advisory.Parameters.AddWithValue("email", email);
            await advisory.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var existing = new NpgsqlCommand(
            "SELECT id, confirmed_at IS NOT NULL, confirmation_sent_at FROM alerts WHERE email = @email AND query = @query", connection, transaction))
        {
            existing.Parameters.AddWithValue("email", email);
            existing.Parameters.AddWithValue("query", query);
            await using var reader = await existing.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                var (id, confirmed, sentAt) = (reader.GetInt64(0), reader.GetBoolean(1), reader.GetFieldValue<DateTimeOffset>(2));
                await reader.DisposeAsync();
                if (confirmed || now - sentAt < options.ConfirmationResendAfter)
                {
                    return (CreateOutcome.NothingToSend, id, null);
                }

                await using var refresh = new NpgsqlCommand(
                    "UPDATE alerts SET confirm_token_hash = @hash, confirmation_sent_at = @now WHERE id = @id", connection, transaction);
                refresh.Parameters.AddWithValue("hash", hash);
                refresh.Parameters.AddWithValue("now", now);
                refresh.Parameters.AddWithValue("id", id);
                await refresh.ExecuteNonQueryAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return (CreateOutcome.SendConfirmation, id, token);
            }
        }

        await using (var count = new NpgsqlCommand("SELECT count(*) FROM alerts WHERE email = @email", connection, transaction))
        {
            count.Parameters.AddWithValue("email", email);
            if ((long)(await count.ExecuteScalarAsync(cancellationToken))! >= options.MaxAlertsPerAddress)
            {
                return (CreateOutcome.TooManyAlerts, 0, null);
            }
        }

        await using var insert = new NpgsqlCommand("""
            INSERT INTO alerts (email, query, created_at, confirmation_sent_at, confirm_token_hash)
            VALUES (@email, @query, @now, @now, @hash) RETURNING id
            """, connection, transaction);
        insert.Parameters.AddWithValue("email", email);
        insert.Parameters.AddWithValue("query", query);
        insert.Parameters.AddWithValue("now", now);
        insert.Parameters.AddWithValue("hash", hash);
        var alertId = (long)(await insert.ExecuteScalarAsync(cancellationToken))!;
        await transaction.CommitAsync(cancellationToken);
        return (CreateOutcome.SendConfirmation, alertId, token);
    }

    /// <summary>
    /// Confirms the alert whose token this is. Contracts already loaded don't count as new: the
    /// first email lists only contracts from the next run on.
    /// </summary>
    public async Task<Alert?> ConfirmAsync(string token, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand($"""
            UPDATE alerts
            SET confirmed_at = @now, confirm_token_hash = NULL,
                last_run_id = (SELECT max(id) FROM ingestion_runs WHERE status IN ('succeeded', 'partial'))
            WHERE confirm_token_hash = @hash AND confirmed_at IS NULL AND confirmation_sent_at > @oldest
            RETURNING {Columns}
            """);
        var now = time.GetUtcNow();
        command.Parameters.AddWithValue("hash", AlertTokens.Hash(token));
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("oldest", now - options.ConfirmationLifetime);
        return await SingleAsync(command, cancellationToken);
    }

    public async Task<Alert?> FindAsync(long id, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand($"SELECT {Columns} FROM alerts WHERE id = @id");
        command.Parameters.AddWithValue("id", id);
        return await SingleAsync(command, cancellationToken);
    }

    public async Task<bool> DeleteAsync(long id, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("DELETE FROM alerts WHERE id = @id");
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    /// <summary>Deletes one alert if it is still unconfirmed (its confirmation email could not be sent).</summary>
    public async Task DeleteUnconfirmedAsync(long id, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("DELETE FROM alerts WHERE id = @id AND confirmed_at IS NULL");
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Deletes alerts that were never confirmed, with their addresses.</summary>
    public async Task<int> DeleteUnconfirmedAsync(CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("DELETE FROM alerts WHERE confirmed_at IS NULL AND confirmation_sent_at <= @oldest");
        command.Parameters.AddWithValue("oldest", time.GetUtcNow() - options.ConfirmationLifetime);
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Confirmed alerts that have not had a delivery for this run yet.</summary>
    public async Task<List<Alert>> DueAsync(long runId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand($"""
            SELECT {Columns} FROM alerts a
            WHERE confirmed_at IS NOT NULL AND coalesce(last_run_id, 0) < @run
              AND NOT EXISTS (SELECT 1 FROM alert_deliveries d WHERE d.alert_id = a.id AND d.run_id = @run)
            ORDER BY id
            """);
        command.Parameters.AddWithValue("run", runId);
        var alerts = new List<Alert>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            alerts.Add(Read(reader));
        }

        return alerts;
    }

    /// <summary>
    /// Claims the delivery of this alert for this run. False if it was claimed already, by an
    /// earlier attempt that may or may not have sent the email: then nothing is sent again.
    /// </summary>
    public async Task<bool> ClaimAsync(long alertId, long runId, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO alert_deliveries (alert_id, run_id, status) VALUES (@alert, @run, 'sending')
            ON CONFLICT DO NOTHING
            """);
        command.Parameters.AddWithValue("alert", alertId);
        command.Parameters.AddWithValue("run", runId);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    /// <summary>
    /// Records the outcome. When the email went out, or there was nothing to send, the alert moves on
    /// to this run; after a failure it doesn't, so the next run's email includes these contracts.
    /// </summary>
    public async Task FinishAsync(long alertId, long runId, string status, long count, string? error, CancellationToken cancellationToken)
    {
        await using var batch = dataSource.CreateBatch();
        var finish = new NpgsqlBatchCommand("""
            UPDATE alert_deliveries SET status = @status, contract_count = @count, error = @error, finished_at = now()
            WHERE alert_id = @alert AND run_id = @run
            """);
        finish.Parameters.AddWithValue("status", status);
        finish.Parameters.AddWithValue("count", count);
        finish.Parameters.AddWithValue("error", (object?)error ?? DBNull.Value);
        finish.Parameters.AddWithValue("alert", alertId);
        finish.Parameters.AddWithValue("run", runId);
        batch.BatchCommands.Add(finish);
        if (status != "failed")
        {
            var advance = new NpgsqlBatchCommand("UPDATE alerts SET last_run_id = @run WHERE id = @alert AND coalesce(last_run_id, 0) < @run");
            advance.Parameters.AddWithValue("run", runId);
            advance.Parameters.AddWithValue("alert", alertId);
            batch.BatchCommands.Add(advance);
        }

        await batch.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Entity names, so an email can say «Município de Barcelos» rather than an id.</summary>
    public async Task<string?> EntityNameAsync(long id, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("SELECT display_name FROM entities WHERE id = @id");
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    private static async Task<Alert?> SingleAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    private static Alert Read(NpgsqlDataReader reader) => new(
        reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3),
        reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4),
        reader.IsDBNull(5) ? null : reader.GetInt64(5));
}

using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Radar.Ingestion.Source;

namespace Radar.Ingestion.Storage;

/// <summary>Writes the run log (RF-04) and the record of which file versions are loaded.</summary>
public sealed class RunLog(NpgsqlDataSource dataSource)
{
    public async Task<long> StartAsync(string trigger, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "INSERT INTO ingestion_runs (trigger, status) VALUES (@trigger, 'running') RETURNING id");
        command.Parameters.AddWithValue("trigger", trigger);
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    public async Task FinishAsync(long runId, string status, string? error)
    {
        await using var command = dataSource.CreateCommand(
            "UPDATE ingestion_runs SET status = @status, error = @error, finished_at = now() WHERE id = @id");
        command.Parameters.AddWithValue("id", runId);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.Add(new NpgsqlParameter("error", NpgsqlDbType.Text) { Value = (object?)error ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    public async Task RecordEntitiesAsync(long runId, TimeSpan duration)
    {
        await using var command = dataSource.CreateCommand("UPDATE ingestion_runs SET entities_duration_ms = @ms WHERE id = @id");
        command.Parameters.AddWithValue("id", runId);
        command.Parameters.AddWithValue("ms", (long)duration.TotalMilliseconds);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    /// <summary>Years with contracts read by an older parser: they are loaded again even if the file did not change.</summary>
    public async Task<IReadOnlySet<int>> OutdatedYearsAsync(short parserVersion, CancellationToken cancellationToken)
    {
        var years = new HashSet<int>();
        await using var command = dataSource.CreateCommand("SELECT DISTINCT source_year FROM contracts WHERE parse_version < @version");
        command.Parameters.AddWithValue("version", parserVersion);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            years.Add(reader.GetInt32(0));
        }

        return years;
    }

    public async Task<IReadOnlyDictionary<int, string>> LoadedChecksumsAsync(CancellationToken cancellationToken)
    {
        var checksums = new Dictionary<int, string>();
        await using var command = dataSource.CreateCommand("SELECT year, sha1 FROM source_files");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            checksums[reader.GetInt32(0)] = reader.GetString(1);
        }

        return checksums;
    }

    public async Task RecordLoadedAsync(long runId, SourceFile file, YearLoadResult result, TimeSpan duration)
    {
        await using var batch = dataSource.CreateBatch();
        batch.BatchCommands.Add(Command("""
            INSERT INTO source_files (year, resource_id, url, sha1, size_bytes, source_modified_at, loaded_run_id, contract_count)
            VALUES (@year, @resource, @url, @sha1, @size, @modified, @run,
                    (SELECT count(*) FROM contracts WHERE source_year = @year AND missing_since_run_id IS NULL))
            ON CONFLICT (year) DO UPDATE SET
                resource_id = excluded.resource_id, url = excluded.url, sha1 = excluded.sha1,
                size_bytes = excluded.size_bytes, source_modified_at = excluded.source_modified_at,
                loaded_run_id = excluded.loaded_run_id, loaded_at = now(), contract_count = excluded.contract_count
            """,
            ("year", file.Year, NpgsqlDbType.Integer), ("resource", file.ResourceId, NpgsqlDbType.Text),
            ("url", file.Url.ToString(), NpgsqlDbType.Text), ("sha1", file.Sha1, NpgsqlDbType.Text),
            ("size", file.SizeBytes, NpgsqlDbType.Bigint), ("modified", file.ModifiedAt, NpgsqlDbType.TimestampTz),
            ("run", runId, NpgsqlDbType.Bigint)));

        batch.BatchCommands.Add(Command("""
            INSERT INTO ingestion_run_files (run_id, year, sha1, status, read_count, rejected, inserted, updated,
                unchanged, missing, reappeared, field_changes, problems, rejections, duration_ms)
            VALUES (@run, @year, @sha1, 'loaded', @read, @rejected, @inserted, @updated,
                @unchanged, @missing, @reappeared, @changes, @problems, @rejections, @duration)
            """,
            ("run", runId, NpgsqlDbType.Bigint), ("year", file.Year, NpgsqlDbType.Integer), ("sha1", file.Sha1, NpgsqlDbType.Text),
            ("read", result.ReadCount, NpgsqlDbType.Integer), ("rejected", result.Rejected, NpgsqlDbType.Integer),
            ("inserted", result.Inserted, NpgsqlDbType.Integer), ("updated", result.Updated, NpgsqlDbType.Integer),
            ("unchanged", result.Unchanged, NpgsqlDbType.Integer), ("missing", result.Missing, NpgsqlDbType.Integer),
            ("reappeared", result.Reappeared, NpgsqlDbType.Integer), ("changes", result.FieldChanges, NpgsqlDbType.Integer),
            ("problems", JsonSerializer.Serialize(result.Problems), NpgsqlDbType.Jsonb),
            ("rejections", JsonSerializer.Serialize(result.Rejections), NpgsqlDbType.Jsonb),
            ("duration", (long)duration.TotalMilliseconds, NpgsqlDbType.Bigint)));

        await batch.ExecuteNonQueryAsync(CancellationToken.None);
    }

    public Task RecordSkippedAsync(long runId, SourceFile file) => RecordAsync(runId, file, "skipped", null, TimeSpan.Zero);

    public Task RecordFailedAsync(long runId, SourceFile file, string error, TimeSpan duration) =>
        RecordAsync(runId, file, "failed", error, duration);

    private async Task RecordAsync(long runId, SourceFile file, string status, string? error, TimeSpan duration)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO ingestion_run_files (run_id, year, sha1, status, error, duration_ms)
            VALUES (@run, @year, @sha1, @status, @error, @duration)
            """);
        command.Parameters.AddWithValue("run", runId);
        command.Parameters.AddWithValue("year", file.Year);
        command.Parameters.AddWithValue("sha1", file.Sha1);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.Add(new NpgsqlParameter("error", NpgsqlDbType.Text) { Value = (object?)error ?? DBNull.Value });
        command.Parameters.AddWithValue("duration", (long)duration.TotalMilliseconds);
        await command.ExecuteNonQueryAsync(CancellationToken.None);
    }

    private static NpgsqlBatchCommand Command(string sql, params (string Name, object? Value, NpgsqlDbType Type)[] parameters)
    {
        var command = new NpgsqlBatchCommand(sql);
        foreach (var (name, value, type) in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter(name, type) { Value = value ?? DBNull.Value });
        }

        return command;
    }
}

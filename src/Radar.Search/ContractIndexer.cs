using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Radar.Search;

public sealed record IndexResult(string Mode, string IndexName, int Indexed, int Deleted, long DocumentCount, TimeSpan Duration);

public sealed class SearchOptions
{
    public Uri ElasticsearchUrl { get; set; } = new("http://localhost:9200");

    /// <summary>The alias the API searches. It always points to one complete index.</summary>
    public string Alias { get; set; } = "contracts";

    public int BatchSize { get; set; } = 2_000;

    public int ParallelRequests { get; set; } = 3;
}

/// <summary>
/// Copies contracts from PostgreSQL into Elasticsearch. The index is disposable (ADR-0001):
/// a full rebuild writes a new index and moves the alias to it in one step, so searches never
/// see a half-built index. After that, each run sends only the contracts it touched.
/// Individuals are never indexed (ADR-0004).
/// </summary>
public sealed class ContractIndexer(
    NpgsqlDataSource dataSource, ElasticsearchClient elastic, SearchOptions options, ILogger<ContractIndexer> logger)
{
    private const string Select = """
        SELECT c.id, c.object, c.description, c.procedure_type, c.contract_types, c.main_cpv, c.cpv_codes,
               c.places, c.signed_on, c.published_on, c.year, c.price, c.problems,
               c.missing_since_run_id IS NOT NULL AS missing,
               coalesce(pp.parties, '[]'), c.first_seen_run_id,
               ARRAY(SELECT s.signal FROM contract_signals s WHERE s.contract_id = c.id ORDER BY s.signal) AS signals
        FROM contracts c
        LEFT JOIN LATERAL (
            SELECT json_agg(json_build_object('role', p.role, 'entity_id', p.entity_id, 'name', p.name)
                            ORDER BY p.role, p.position) AS parties
            FROM contract_parties p
            WHERE p.contract_id = c.id AND NOT p.is_individual
        ) pp ON true
        """;

    private static readonly string Mapping = ReadMapping();

    /// <summary>A hash of the mapping file, stored in each index so a changed mapping is noticed.</summary>
    internal static readonly string MappingVersion =
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Mapping)))[..16];

    /// <summary>Indexes what changed since the last indexing, or everything if there is no index yet.</summary>
    public async Task<IndexResult> IndexChangesAsync(CancellationToken cancellationToken)
    {
        var state = await ReadStateAsync(cancellationToken);
        if (state is null || !await elastic.ExistsAsync($"/{state.Value.Index}", cancellationToken))
        {
            return await RebuildAsync(cancellationToken);
        }

        // An index built from an older mapping can't take the new documents: build it again.
        var stored = await elastic.SendAsync(HttpMethod.Get, $"/{state.Value.Index}/_mapping", null, cancellationToken);
        if (stored[state.Value.Index]?["mappings"]?["_meta"]?["mapping_version"]?.GetValue<string>() != MappingVersion)
        {
            logger.LogInformation("The mapping of {Index} is out of date; rebuilding", state.Value.Index);
            return await RebuildAsync(cancellationToken);
        }

        var clock = Stopwatch.StartNew();
        var upTo = await LatestRunAsync(cancellationToken);
        var (indexed, deleted) = upTo > state.Value.RunId
            ? await CopyAsync(state.Value.Index, $"{Select} WHERE c.touched_run_id > @since", state.Value.RunId, cancellationToken)
            : (0, 0);

        await elastic.SendAsync(HttpMethod.Post, $"/{state.Value.Index}/_refresh", null, cancellationToken);
        var count = await CountAsync(state.Value.Index, cancellationToken);
        await WriteStateAsync(state.Value.Index, upTo, count, cancellationToken);

        logger.LogInformation("Indexed changes up to run {Run}: {Indexed} indexed, {Deleted} deleted", upTo, indexed, deleted);
        return new IndexResult("changes", state.Value.Index, indexed, deleted, count, clock.Elapsed);
    }

    /// <summary>Builds a new index from every current contract and moves the alias to it.</summary>
    public async Task<IndexResult> RebuildAsync(CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var index = $"{options.Alias}-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
        var upTo = await LatestRunAsync(cancellationToken);

        var mapping = JsonNode.Parse(Mapping)!;
        mapping["settings"]!["refresh_interval"] = "-1"; // no refreshes while loading
        mapping["mappings"]!["_meta"] = new JsonObject { ["mapping_version"] = MappingVersion };
        await elastic.SendAsync(HttpMethod.Put, $"/{index}", mapping, cancellationToken);
        try
        {
            var (indexed, _) = await CopyAsync(index, $"{Select} WHERE c.missing_since_run_id IS NULL", null, cancellationToken);

            await elastic.SendAsync(HttpMethod.Put, $"/{index}/_settings", new JsonObject { ["index"] = new JsonObject { ["refresh_interval"] = null } }, cancellationToken);
            await elastic.SendAsync(HttpMethod.Post, $"/{index}/_refresh", null, cancellationToken);
            var count = await CountAsync(index, cancellationToken);
            var previous = await AliasTargetsAsync(cancellationToken);

            var actions = new JsonArray();
            foreach (var old in previous)
            {
                actions.Add(new JsonObject { ["remove"] = new JsonObject { ["index"] = old, ["alias"] = options.Alias } });
            }

            actions.Add(new JsonObject { ["add"] = new JsonObject { ["index"] = index, ["alias"] = options.Alias } });
            await elastic.SendAsync(HttpMethod.Post, "/_aliases", new JsonObject { ["actions"] = actions }, cancellationToken);
            await WriteStateAsync(index, upTo, count, cancellationToken);

            foreach (var old in previous)
            {
                await elastic.SendAsync(HttpMethod.Delete, $"/{old}", null, cancellationToken);
            }

            logger.LogInformation("Built index {Index} with {Count} contracts in {Seconds:F0} s", index, count, clock.Elapsed.TotalSeconds);
            return new IndexResult("rebuild", index, indexed, 0, count, clock.Elapsed);
        }
        catch
        {
            await elastic.SendAsync(HttpMethod.Delete, $"/{index}", null, CancellationToken.None);
            throw;
        }
    }

    private async Task<(int Indexed, int Deleted)> CopyAsync(string index, string sql, long? since, CancellationToken cancellationToken)
    {
        int indexed = 0, deleted = 0, inBatch = 0;
        var batch = new StringBuilder();
        var pending = new List<Task>();

        await using var command = dataSource.CreateCommand(sql);
        command.CommandTimeout = 0;
        if (since is { } run)
        {
            command.Parameters.AddWithValue("since", run);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var id = reader.GetInt64(0);
            if (reader.GetBoolean(13))
            {
                batch.Append("{\"delete\":{\"_id\":\"").Append(id).Append("\"}}\n");
                deleted++;
            }
            else
            {
                batch.Append("{\"index\":{\"_id\":\"").Append(id).Append("\"}}\n");
                batch.Append(ContractDocument.Build(reader)).Append('\n');
                indexed++;
            }

            if (++inBatch == options.BatchSize)
            {
                await SendAsync(index, batch, pending, cancellationToken);
                inBatch = 0;
            }
        }

        if (inBatch > 0)
        {
            await SendAsync(index, batch, pending, cancellationToken);
        }

        await Task.WhenAll(pending);
        return (indexed, deleted);
    }

    // Keeps a few bulk requests in flight while the next batch is read from PostgreSQL.
    private async Task SendAsync(string index, StringBuilder batch, List<Task> pending, CancellationToken cancellationToken)
    {
        pending.Add(elastic.BulkAsync(index, batch.ToString(), cancellationToken));
        batch.Clear();
        if (pending.Count >= options.ParallelRequests)
        {
            var done = await Task.WhenAny(pending);
            pending.Remove(done);
            await done;
        }
    }

    private async Task<List<string>> AliasTargetsAsync(CancellationToken cancellationToken)
    {
        if (!await elastic.ExistsAsync($"/_alias/{options.Alias}", cancellationToken))
        {
            return [];
        }

        var result = await elastic.SendAsync(HttpMethod.Get, $"/_alias/{options.Alias}", null, cancellationToken);
        return [.. result.AsObject().Select(p => p.Key)];
    }

    private async Task<long> CountAsync(string index, CancellationToken cancellationToken) =>
        (await elastic.SendAsync(HttpMethod.Get, $"/{index}/_count", null, cancellationToken))["count"]!.GetValue<long>();

    private async Task<long> LatestRunAsync(CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("SELECT coalesce(max(id), 0) FROM ingestion_runs");
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private async Task<(string Index, long RunId)?> ReadStateAsync(CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("SELECT index_name, indexed_run_id FROM search_index_state WHERE alias = @alias");
        command.Parameters.AddWithValue("alias", options.Alias);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? (reader.GetString(0), reader.GetInt64(1)) : null;
    }

    private async Task WriteStateAsync(string index, long runId, long count, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("""
            INSERT INTO search_index_state (alias, index_name, indexed_run_id, document_count)
            VALUES (@alias, @index, @run, @count)
            ON CONFLICT (alias) DO UPDATE SET index_name = excluded.index_name, indexed_run_id = excluded.indexed_run_id,
                document_count = excluded.document_count, indexed_at = now()
            """);
        command.Parameters.AddWithValue("alias", options.Alias);
        command.Parameters.AddWithValue("index", index);
        command.Parameters.AddWithValue("run", runId);
        command.Parameters.AddWithValue("count", count);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string ReadMapping()
    {
        using var stream = typeof(ContractIndexer).Assembly.GetManifestResourceStream("Radar.Search.contracts-index.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>Turns one row of <see cref="ContractIndexer"/>'s query into a search document.</summary>
internal static class ContractDocument
{
    public static string Build(NpgsqlDataReader row)
    {
        var places = Places(row.GetFieldValue<string[]>(7));
        var mainCpv = Nullable<string>(row, 5);
        var document = new JsonObject
        {
            ["id"] = row.GetInt64(0),
            ["object"] = Nullable<string>(row, 1),
            ["description"] = Nullable<string>(row, 2),
            ["procedure_type"] = Nullable<string>(row, 3),
            ["contract_types"] = Array(row.GetFieldValue<string[]>(4)),
            ["main_cpv"] = mainCpv,
            ["cpv_division"] = mainCpv is { Length: >= 2 } ? mainCpv[..2] : null,
            ["cpv_codes"] = Array(row.GetFieldValue<string[]>(6)),
            ["districts"] = Array(places.Districts),
            ["municipalities"] = Array(places.Municipalities),
            ["signed_on"] = row.IsDBNull(8) ? null : row.GetFieldValue<DateOnly>(8).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["published_on"] = row.IsDBNull(9) ? null : row.GetFieldValue<DateOnly>(9).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            ["year"] = row.IsDBNull(10) ? null : row.GetInt32(10),
            ["price"] = row.IsDBNull(11) ? null : row.GetDecimal(11),
            ["problems"] = Array(row.GetFieldValue<string[]>(12)),
            ["first_seen_run"] = row.GetInt64(15),
            ["signals"] = Array(row.GetFieldValue<string[]>(16)),
        };

        var authorities = new JsonArray();
        var awardees = new JsonArray();
        foreach (var party in JsonDocument.Parse(row.GetString(14)).RootElement.EnumerateArray())
        {
            var item = new JsonObject
            {
                ["entity_id"] = party.GetProperty("entity_id").ValueKind == JsonValueKind.Number ? party.GetProperty("entity_id").GetInt64() : null,
                ["name"] = party.GetProperty("name").GetString(),
            };
            (party.GetProperty("role").GetString() == "authority" ? authorities : awardees).Add(item);
        }

        document["authorities"] = authorities;
        document["awardees"] = awardees;
        return document.ToJsonString();
    }

    /// <summary>«Portugal, Braga, Barcelos» is country, district, municipality. Other countries are left out.</summary>
    internal static (string[] Districts, string[] Municipalities) Places(string[] places)
    {
        var districts = new List<string>();
        var municipalities = new List<string>();
        foreach (var place in places)
        {
            var parts = place.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (parts is not ["Portugal", ..])
            {
                continue;
            }

            if (parts.Length >= 2 && !districts.Contains(parts[1]))
            {
                districts.Add(parts[1]);
            }

            if (parts.Length >= 3 && !municipalities.Contains(parts[2]))
            {
                municipalities.Add(parts[2]);
            }
        }

        return ([.. districts], [.. municipalities]);
    }

    private static T? Nullable<T>(NpgsqlDataReader row, int ordinal) where T : class =>
        row.IsDBNull(ordinal) ? null : row.GetFieldValue<T>(ordinal);

    private static JsonArray Array(string[] values) => new([.. values.Select(v => (JsonNode?)JsonValue.Create(v))]);
}

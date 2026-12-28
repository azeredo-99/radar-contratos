using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Radar.Ingestion.Parsing;

namespace Radar.Ingestion.Storage;

public sealed record YearLoadResult(
    int ReadCount,
    int Rejected,
    int Inserted,
    int Updated,
    int Unchanged,
    int Missing,
    int Reappeared,
    int FieldChanges,
    IReadOnlyDictionary<string, int> Problems,
    IReadOnlyDictionary<string, int> Rejections,
    int Reparsed = 0);

/// <summary>
/// Loads one yearly file in a single transaction (ADR-0002): every contract is copied into a
/// staging table, then merged by <c>idcontrato</c>. If anything fails or the load is cancelled,
/// the transaction rolls back and the previous data stays as it was.
/// </summary>
public sealed class ContractLoader(NpgsqlDataSource dataSource)
{
    public const string RejectDuplicateId = "duplicate_id";

    private const string StageColumns =
        "id, source_year, year, procedure_id, procedure_type, object, description, contract_types, " +
        "published_on, signed_on, award_decided_on, closed_on, price, base_price, effective_price, " +
        "execution_days, main_cpv, cpv_codes, places, regime, legal_basis, centralised, status, " +
        "problems, raw, raw_hash";

    private const string CreateStage = """
        CREATE TEMP TABLE stage_contracts (
            id bigint PRIMARY KEY, source_year int NOT NULL, year int, procedure_id bigint,
            procedure_type text, object text, description text, contract_types text[] NOT NULL,
            published_on date, signed_on date, award_decided_on date, closed_on date,
            price numeric, base_price numeric, effective_price numeric, execution_days int,
            main_cpv text, cpv_codes text[] NOT NULL, places text[] NOT NULL, regime text,
            legal_basis text, centralised boolean, status text, problems text[] NOT NULL,
            raw jsonb NOT NULL, raw_hash bytea NOT NULL, parties jsonb NOT NULL
        ) ON COMMIT DROP
        """;

    // Classifies every staged contract against what is stored. A contract counts as changed only
    // if its JSON differs, not merely its text: a new hash with equal JSON just refreshes the hash.
    // The parser version is a constant, written into the SQL: CREATE TABLE AS takes no parameters.
    private static readonly string Classify = $"""
        ANALYZE stage_contracts;
        CREATE TEMP TABLE stage_diff ON COMMIT DROP AS
        SELECT s.id,
               c.id IS NULL AS is_new,
               c.id IS NOT NULL AND c.raw_hash <> s.raw_hash AND c.raw <> s.raw AS is_changed,
               c.id IS NOT NULL AND c.raw_hash <> s.raw_hash AND c.raw = s.raw AS hash_only,
               c.id IS NOT NULL AND NOT (c.raw_hash <> s.raw_hash AND c.raw <> s.raw)
                   AND c.parse_version < {ContractParser.Version} AS reparse,
               c.missing_since_run_id IS NOT NULL AS was_missing,
               c.id IS NOT NULL AND c.source_year <> s.source_year AS moved
        FROM stage_contracts s
        LEFT JOIN contracts c ON c.id = s.id;
        ANALYZE stage_diff;
        """;

    private const string Merge = """
        INSERT INTO contract_changes (contract_id, run_id, field, old_value, new_value)
        SELECT c.id, @run, k.key, c.raw -> k.key, s.raw -> k.key
        FROM stage_diff d
        JOIN stage_contracts s ON s.id = d.id
        JOIN contracts c ON c.id = d.id
        CROSS JOIN LATERAL (SELECT jsonb_object_keys(s.raw) AS key UNION SELECT jsonb_object_keys(c.raw)) k
        WHERE d.is_changed AND (c.raw -> k.key) IS DISTINCT FROM (s.raw -> k.key);

        INSERT INTO contracts (
            id, source_year, year, procedure_id, procedure_type, object, description, contract_types,
            published_on, signed_on, award_decided_on, closed_on, price, base_price, effective_price,
            execution_days, main_cpv, cpv_codes, places, regime, legal_basis, centralised, status,
            problems, raw, raw_hash, first_seen_run_id, changed_run_id, touched_run_id, parse_version)
        SELECT s.id, s.source_year, s.year, s.procedure_id, s.procedure_type, s.object, s.description, s.contract_types,
               s.published_on, s.signed_on, s.award_decided_on, s.closed_on, s.price, s.base_price, s.effective_price,
               s.execution_days, s.main_cpv, s.cpv_codes, s.places, s.regime, s.legal_basis, s.centralised, s.status,
               s.problems, s.raw, s.raw_hash, @run, @run, @run, @version
        FROM stage_contracts s
        JOIN stage_diff d ON d.id = s.id
        WHERE d.is_new;

        UPDATE contracts c SET
            source_year = s.source_year, year = s.year, procedure_id = s.procedure_id,
            procedure_type = s.procedure_type, object = s.object, description = s.description,
            contract_types = s.contract_types, published_on = s.published_on, signed_on = s.signed_on,
            award_decided_on = s.award_decided_on, closed_on = s.closed_on, price = s.price,
            base_price = s.base_price, effective_price = s.effective_price, execution_days = s.execution_days,
            main_cpv = s.main_cpv, cpv_codes = s.cpv_codes, places = s.places, regime = s.regime,
            legal_basis = s.legal_basis, centralised = s.centralised, status = s.status,
            problems = s.problems, raw = s.raw, raw_hash = s.raw_hash,
            changed_run_id = @run, touched_run_id = @run, missing_since_run_id = NULL, parse_version = @version
        FROM stage_contracts s
        JOIN stage_diff d ON d.id = s.id
        WHERE c.id = s.id AND d.is_changed;

        -- Unchanged contracts are only touched when there is something to record.
        UPDATE contracts c SET
            source_year = s.source_year, raw_hash = s.raw_hash, missing_since_run_id = NULL,
            touched_run_id = CASE WHEN d.was_missing THEN @run ELSE c.touched_run_id END
        FROM stage_contracts s
        JOIN stage_diff d ON d.id = s.id
        WHERE c.id = s.id AND NOT d.is_new AND NOT d.is_changed AND (d.was_missing OR d.moved OR d.hash_only);

        -- Same JSON, read by a newer parser: refresh the parsed columns and reindex, without
        -- recording a change (the source did not change, so changed_run_id stays).
        UPDATE contracts c SET
            year = s.year, procedure_id = s.procedure_id, procedure_type = s.procedure_type,
            object = s.object, description = s.description, contract_types = s.contract_types,
            published_on = s.published_on, signed_on = s.signed_on, award_decided_on = s.award_decided_on,
            closed_on = s.closed_on, price = s.price, base_price = s.base_price,
            effective_price = s.effective_price, execution_days = s.execution_days, main_cpv = s.main_cpv,
            cpv_codes = s.cpv_codes, places = s.places, regime = s.regime, legal_basis = s.legal_basis,
            centralised = s.centralised, status = s.status, problems = s.problems,
            parse_version = @version, touched_run_id = @run
        FROM stage_contracts s
        JOIN stage_diff d ON d.id = s.id
        WHERE c.id = s.id AND d.reparse;

        DELETE FROM contract_parties p
        USING stage_diff d
        WHERE p.contract_id = d.id AND (d.is_changed OR d.reparse);

        INSERT INTO contract_parties (contract_id, role, position, nif, nif_status, country, name, is_individual)
        SELECT s.id, p.role, p.position, p.nif, p.nif_status, p.country, p.name, p.is_individual
        FROM stage_contracts s
        JOIN stage_diff d ON d.id = s.id
        CROSS JOIN LATERAL jsonb_to_recordset(s.parties)
            AS p(role text, position smallint, nif text, nif_status text, country text, name text, is_individual boolean)
        WHERE d.is_new OR d.is_changed OR d.reparse;
        """;

    // Contracts that were in this year's file before and are not any more. They are kept, not deleted.
    private const string MarkMissing = """
        UPDATE contracts c SET missing_since_run_id = @run, touched_run_id = @run
        WHERE c.source_year = @year
          AND c.missing_since_run_id IS NULL
          AND NOT EXISTS (SELECT 1 FROM stage_contracts s WHERE s.id = c.id)
        """;

    private const string Counts = """
        SELECT count(*) FILTER (WHERE is_new),
               count(*) FILTER (WHERE is_changed),
               count(*) FILTER (WHERE NOT is_new AND NOT is_changed),
               count(*) FILTER (WHERE was_missing),
               (SELECT count(*) FROM contract_changes WHERE run_id = @run AND contract_id IN (SELECT id FROM stage_diff WHERE is_changed)),
               count(*) FILTER (WHERE reparse)
        FROM stage_diff
        """;

    private static readonly JsonSerializerOptions PartyJson = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task<YearLoadResult> LoadAsync(
        long runId, int sourceYear, IAsyncEnumerable<JsonElement> elements, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await Execute(connection, CreateStage, cancellationToken);
        var (read, problems, rejections) = await CopyAsync(connection, sourceYear, elements, cancellationToken);

        await Execute(connection, Classify, cancellationToken);
        await Execute(connection, Merge, cancellationToken, ("run", runId), ("version", ContractParser.Version));
        var missing = await Execute(connection, MarkMissing, cancellationToken, ("run", runId), ("year", sourceYear));

        int inserted, updated, unchanged, reappeared, fieldChanges, reparsed;
        await using (var command = new NpgsqlCommand(Counts, connection))
        {
            command.Parameters.AddWithValue("run", runId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            await reader.ReadAsync(cancellationToken);
            (inserted, updated, unchanged, reappeared, fieldChanges, reparsed) =
                ((int)reader.GetInt64(0), (int)reader.GetInt64(1), (int)reader.GetInt64(2), (int)reader.GetInt64(3), (int)reader.GetInt64(4), (int)reader.GetInt64(5));
        }

        await transaction.CommitAsync(cancellationToken);

        return new YearLoadResult(
            read, rejections.Values.Sum(), inserted, updated, unchanged, missing, reappeared, fieldChanges, problems, rejections, reparsed);
    }

    private static async Task<(int Read, Dictionary<string, int> Problems, Dictionary<string, int> Rejections)> CopyAsync(
        NpgsqlConnection connection, int sourceYear, IAsyncEnumerable<JsonElement> elements, CancellationToken cancellationToken)
    {
        var read = 0;
        var seen = new HashSet<long>();
        var problems = new Dictionary<string, int>();
        var rejections = new Dictionary<string, int>();

        await using var writer = await connection.BeginBinaryImportAsync(
            $"COPY stage_contracts ({StageColumns}, parties) FROM STDIN (FORMAT BINARY)", cancellationToken);

        await foreach (var element in elements.WithCancellation(cancellationToken))
        {
            read++;
            var outcome = ContractParser.Parse(element);
            if (outcome.Contract is not { } contract)
            {
                Count(rejections, outcome.RejectReason!);
                continue;
            }

            if (!seen.Add(contract.Id))
            {
                Count(rejections, RejectDuplicateId);
                continue;
            }

            foreach (var problem in contract.Problems)
            {
                Count(problems, problem);
            }

            await WriteRowAsync(writer, sourceYear, contract, cancellationToken);
        }

        await writer.CompleteAsync(cancellationToken);
        return (read, problems, rejections);
    }

    private static async Task WriteRowAsync(NpgsqlBinaryImporter writer, int sourceYear, ContractRecord c, CancellationToken ct)
    {
        await writer.StartRowAsync(ct);
        await writer.WriteAsync(c.Id, NpgsqlDbType.Bigint, ct);
        await writer.WriteAsync(sourceYear, NpgsqlDbType.Integer, ct);
        await WriteNullable(writer, c.Year, NpgsqlDbType.Integer, ct);
        await WriteNullable(writer, c.ProcedureId, NpgsqlDbType.Bigint, ct);
        await WriteNullable(writer, c.ProcedureType, NpgsqlDbType.Text, ct);
        await WriteNullable(writer, c.Object, NpgsqlDbType.Text, ct);
        await WriteNullable(writer, c.Description, NpgsqlDbType.Text, ct);
        await writer.WriteAsync(c.ContractTypes, NpgsqlDbType.Array | NpgsqlDbType.Text, ct);
        await WriteNullable(writer, c.PublishedOn, NpgsqlDbType.Date, ct);
        await WriteNullable(writer, c.SignedOn, NpgsqlDbType.Date, ct);
        await WriteNullable(writer, c.AwardDecidedOn, NpgsqlDbType.Date, ct);
        await WriteNullable(writer, c.ClosedOn, NpgsqlDbType.Date, ct);
        await WriteNullable(writer, c.Price, NpgsqlDbType.Numeric, ct);
        await WriteNullable(writer, c.BasePrice, NpgsqlDbType.Numeric, ct);
        await WriteNullable(writer, c.EffectivePrice, NpgsqlDbType.Numeric, ct);
        await WriteNullable(writer, c.ExecutionDays, NpgsqlDbType.Integer, ct);
        await WriteNullable(writer, c.MainCpv, NpgsqlDbType.Text, ct);
        await writer.WriteAsync(c.CpvCodes, NpgsqlDbType.Array | NpgsqlDbType.Text, ct);
        await writer.WriteAsync(c.Places, NpgsqlDbType.Array | NpgsqlDbType.Text, ct);
        await WriteNullable(writer, c.Regime, NpgsqlDbType.Text, ct);
        await WriteNullable(writer, c.LegalBasis, NpgsqlDbType.Text, ct);
        await WriteNullable(writer, c.Centralised, NpgsqlDbType.Boolean, ct);
        await WriteNullable(writer, c.Status, NpgsqlDbType.Text, ct);
        await writer.WriteAsync(c.Problems, NpgsqlDbType.Array | NpgsqlDbType.Text, ct);
        await writer.WriteAsync(c.RawJson, NpgsqlDbType.Jsonb, ct);
        await writer.WriteAsync(c.RawHash, NpgsqlDbType.Bytea, ct);
        await writer.WriteAsync(PartiesJson(c.Parties), NpgsqlDbType.Jsonb, ct);
    }

    internal static string PartiesJson(IReadOnlyList<PartyRecord> parties) =>
        JsonSerializer.Serialize(
            parties.Select(p => new
            {
                Role = p.Role == PartyRole.Authority ? "authority" : "awardee",
                p.Position,
                p.Nif,
                NifStatus = p.NifStatus.ToString().ToLowerInvariant(),
                p.Country,
                p.Name,
                p.IsIndividual,
            }),
            PartyJson);

    private static Task WriteNullable<T>(NpgsqlBinaryImporter writer, T? value, NpgsqlDbType type, CancellationToken ct)
        where T : struct =>
        value is { } v ? writer.WriteAsync(v, type, ct) : writer.WriteNullAsync(ct);

    private static Task WriteNullable(NpgsqlBinaryImporter writer, string? value, NpgsqlDbType type, CancellationToken ct) =>
        value is not null ? writer.WriteAsync(value, type, ct) : writer.WriteNullAsync(ct);

    private static void Count(Dictionary<string, int> counts, string key) =>
        counts[key] = counts.GetValueOrDefault(key) + 1;

    private static async Task<int> Execute(
        NpgsqlConnection connection, string sql, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

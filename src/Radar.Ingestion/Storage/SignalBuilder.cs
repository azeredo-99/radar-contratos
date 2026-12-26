using Npgsql;

namespace Radar.Ingestion.Storage;

public sealed record SignalBuildResult(int DirectAwardAfterLimit, int SingleBid, int ContractsChanged);

/// <summary>
/// Computes the signals of every current contract (RF-10, ADR-0008). Contracts whose signals
/// changed are marked as touched by the run, so the search index picks them up.
/// </summary>
public sealed class SignalBuilder(NpgsqlDataSource dataSource)
{
    /// <summary>Under the 2018 regime, the cumulative limits of art. 113.º, n.º 2 of the CCP.</summary>
    public const decimal GoodsAndServicesLimit = 20_000m;

    public const decimal WorksLimit = 30_000m;

    /// <summary>
    /// The last day of signing evaluated. DL 177/2026 raised the limits for procedures started from
    /// 1 October 2026, and the data doesn't say when a procedure started.
    /// </summary>
    public static readonly DateOnly LastEvaluatedSigning = new(2026, 9, 30);

    // Direct awards chosen by the value of the contract (art. 19.º or 20.º, n.º 1, of the CCP):
    // alínea d) under the regime in force since 2018, alínea a) under the earlier one. Only contracts
    // with one authority and one awardee that is an entity (never an individual) take part.
    private const string ValueAwards = """
        CREATE TEMP TABLE value_awards ON COMMIT DROP AS
        WITH bases AS MATERIALIZED (
            -- Few distinct texts, so each is read once: a regular expression per contract is slow.
            SELECT legal_basis,
                   substring(legal_basis from '^Artigo (19|20)\.º')::int AS article,
                   lower(substring(legal_basis from '^Artigo (?:19|20)\.º[^;]*?al[íi]nea ([ad])\)')) AS alinea
            FROM (SELECT DISTINCT legal_basis FROM contracts
                  WHERE procedure_type = 'Ajuste Direto Regime Geral' AND (legal_basis LIKE 'Artigo 19.º%' OR legal_basis LIKE 'Artigo 20.º%')) t
        ),
        direct AS (
            SELECT c.id, c.signed_on, least(coalesce(c.award_decided_on, c.signed_on), c.signed_on) AS decided_on, c.price,
                   b.article, b.alinea
            FROM contracts c
            JOIN bases b ON b.legal_basis = c.legal_basis
            WHERE c.missing_since_run_id IS NULL AND c.procedure_type = 'Ajuste Direto Regime Geral'
              AND c.price > 0 AND c.signed_on IS NOT NULL
        )
        SELECT d.*, s.authority_id, s.awardee_id
        FROM direct d
        JOIN LATERAL (
            SELECT max(p.entity_id) FILTER (WHERE p.role = 'authority') AS authority_id,
                   max(p.entity_id) FILTER (WHERE p.role = 'awardee') AS awardee_id
            FROM contract_parties p
            WHERE p.contract_id = d.id
            HAVING count(*) FILTER (WHERE p.role = 'authority') = 1
               AND count(*) FILTER (WHERE p.role = 'awardee') = 1
               AND bool_and(p.entity_id IS NOT NULL AND NOT p.is_individual)
        ) s ON true
        WHERE d.alinea IS NOT NULL;
        CREATE INDEX ON value_awards (authority_id, awardee_id, article);
        ANALYZE value_awards;
        """;

    // A 2018-regime direct award to a company that, before it was decided, had already received
    // from the same authority, by value-based direct awards of the same article, signed in that
    // year or the two before, a total at or above the limit.
    private const string Compute = """
        CREATE TEMP TABLE new_signals ON COMMIT DROP AS
        SELECT c.id AS contract_id, 'direct_award_after_limit'::text AS signal,
               jsonb_build_object(
                   'article', c.article,
                   'limit', CASE c.article WHEN 20 THEN @goods ELSE @works END,
                   'priorTotal', sum(p.price),
                   'priorCount', count(*),
                   'fromYear', extract(year from c.decided_on)::int - 2,
                   'priorContracts', (array_agg(p.id ORDER BY p.signed_on DESC, p.id))[1:20]) AS details
        FROM value_awards c
        JOIN value_awards p ON p.authority_id = c.authority_id AND p.awardee_id = c.awardee_id AND p.article = c.article
         AND p.id <> c.id AND p.signed_on < c.decided_on
         AND extract(year from p.signed_on) >= extract(year from c.decided_on) - 2
        WHERE c.alinea = 'd' AND c.signed_on BETWEEN '2018-01-01' AND @last
        GROUP BY c.id, c.article, c.decided_on
        HAVING sum(p.price) >= CASE c.article WHEN 20 THEN @goods ELSE @works END;

        -- Public tenders, open to any company, with a published list of bidders.
        CREATE TEMP TABLE tenders ON COMMIT DROP AS
        SELECT c.id, c.year, jsonb_array_length(c.raw->'concorrentes') AS bidders
        FROM contracts c
        WHERE c.missing_since_run_id IS NULL AND c.procedure_type = 'Concurso público' AND c.year IS NOT NULL
          AND jsonb_typeof(c.raw->'concorrentes') = 'array';
        DELETE FROM tenders WHERE bidders = 0;

        -- A public tender whose list of bidders has one name.
        INSERT INTO new_signals (contract_id, signal, details)
        SELECT id, 'single_bid', jsonb_build_object('bidders', 1) FROM tenders WHERE bidders = 1;
        """;

    // Only a change in which signals a contract has matters to the search index.
    private const string Apply = """
        UPDATE contracts c SET touched_run_id = @run
        FROM (
            SELECT coalesce(n.contract_id, o.contract_id) AS id
            FROM new_signals n
            FULL JOIN contract_signals o ON o.contract_id = n.contract_id AND o.signal = n.signal
            WHERE n.contract_id IS NULL OR o.contract_id IS NULL
        ) changed
        WHERE c.id = changed.id AND c.touched_run_id < @run;
        """;

    private const string Replace = """
        DELETE FROM contract_signals;
        INSERT INTO contract_signals (contract_id, signal, details) SELECT contract_id, signal, details FROM new_signals;

        DELETE FROM signal_years;
        INSERT INTO signal_years (signal, year, evaluated, flagged)
        SELECT 'direct_award_after_limit', extract(year from v.signed_on)::int, count(*), count(n.contract_id)
        FROM value_awards v
        LEFT JOIN new_signals n ON n.contract_id = v.id AND n.signal = 'direct_award_after_limit'
        WHERE v.alinea = 'd' AND v.signed_on BETWEEN '2018-01-01' AND @last
        GROUP BY 1, 2;
        INSERT INTO signal_years (signal, year, evaluated, flagged)
        SELECT 'single_bid', t.year, count(*), count(*) FILTER (WHERE t.bidders = 1)
        FROM tenders t
        GROUP BY 1, 2;
        """;

    public async Task<SignalBuildResult> RebuildAsync(long runId, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await ExecuteAsync(connection, ValueAwards, cancellationToken);
        await using (var compute = new NpgsqlCommand(Compute, connection) { CommandTimeout = 0 })
        {
            compute.Parameters.AddWithValue("goods", GoodsAndServicesLimit);
            compute.Parameters.AddWithValue("works", WorksLimit);
            compute.Parameters.AddWithValue("last", LastEvaluatedSigning);
            await compute.ExecuteNonQueryAsync(cancellationToken);
        }

        int changed;
        await using (var apply = new NpgsqlCommand(Apply, connection) { CommandTimeout = 0 })
        {
            apply.Parameters.AddWithValue("run", runId);
            changed = await apply.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var replace = new NpgsqlCommand(Replace, connection) { CommandTimeout = 0 })
        {
            replace.Parameters.AddWithValue("last", LastEvaluatedSigning);
            await replace.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var count = new NpgsqlCommand("SELECT signal, count(*)::int FROM contract_signals GROUP BY signal", connection);
        var counts = new Dictionary<string, int>();
        await using (var reader = await count.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                counts[reader.GetString(0)] = reader.GetInt32(1);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return new SignalBuildResult(counts.GetValueOrDefault("direct_award_after_limit"), counts.GetValueOrDefault("single_bid"), changed);
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}

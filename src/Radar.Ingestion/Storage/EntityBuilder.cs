using Npgsql;

namespace Radar.Ingestion.Storage;

public sealed record EntityBuildResult(int NewEntities, int LinkedParties, int Entities, int Names, int RemovedEntities);

/// <summary>
/// Builds entities from contract parties (ADR-0003). Entity ids are stable: an entity is keyed by
/// country and identifier, so a rebuild never renumbers it. Names and totals are recomputed from
/// the current contracts each time, in one transaction.
/// </summary>
public sealed class EntityBuilder(NpgsqlDataSource dataSource)
{
    // Parties that identify an entity: a valid Portuguese NIF of a company or public body,
    // or a foreign identifier. Individuals and missing or invalid NIFs are left out.
    private const string Eligible = "p.nif_status IN ('valid', 'foreign') AND NOT p.is_individual";

    private const string KeyCountry = "CASE WHEN p.nif_status = 'valid' THEN 'PRT' ELSE p.country END";

    private const string KeyIdentifier = "CASE WHEN p.nif_status = 'valid' THEN p.nif ELSE upper(regexp_replace(p.nif, '\\s', '', 'g')) END";

    private static readonly string AddEntities = $"""
        INSERT INTO entities (country, identifier)
        SELECT DISTINCT {KeyCountry}, {KeyIdentifier}
        FROM contract_parties p
        WHERE p.entity_id IS NULL AND {Eligible}
        ON CONFLICT (country, identifier) DO NOTHING
        """;

    // Only parties without an entity are linked: parties of changed contracts are rewritten by
    // the loader, so they arrive here unlinked.
    private static readonly string LinkParties = $"""
        UPDATE contract_parties p SET entity_id = e.id
        FROM entities e
        WHERE p.entity_id IS NULL AND {Eligible}
          AND e.country = {KeyCountry} AND e.identifier = {KeyIdentifier}
        """;

    private const string RebuildNames = """
        TRUNCATE entity_names;
        CREATE TEMP TABLE current_parties ON COMMIT DROP AS
        SELECT p.entity_id, p.role, p.contract_id, p.name, c.signed_on, c.price
        FROM contract_parties p
        JOIN contracts c ON c.id = p.contract_id
        WHERE p.entity_id IS NOT NULL AND c.missing_since_run_id IS NULL;
        ANALYZE current_parties;

        INSERT INTO entity_names (entity_id, name, contract_count, recent_count, first_signed_on, last_signed_on)
        SELECT cp.entity_id, cp.name, count(*),
               count(*) FILTER (WHERE cp.signed_on > l.last_on - interval '2 years'),
               min(cp.signed_on), max(cp.signed_on)
        FROM current_parties cp
        JOIN (SELECT entity_id, max(signed_on) AS last_on FROM current_parties GROUP BY entity_id) l USING (entity_id)
        WHERE cp.name IS NOT NULL
        GROUP BY cp.entity_id, cp.name;
        """;

    // The display name is the spelling used most in the last two years of the entity's contracts;
    // ties go to the most recently used, then to the most used overall.
    private const string RebuildTotals = """
        UPDATE entities e SET
            display_name = coalesce(n.name, e.identifier),
            name_count = coalesce(n.name_count, 0),
            authority_contracts = coalesce(t.authority_contracts, 0),
            authority_value = coalesce(t.authority_value, 0),
            awardee_contracts = coalesce(t.awardee_contracts, 0),
            awardee_value = coalesce(t.awardee_value, 0),
            first_signed_on = t.first_signed_on,
            last_signed_on = t.last_signed_on
        FROM entities e2
        LEFT JOIN (
            SELECT DISTINCT ON (entity_id) entity_id, name, count(*) OVER (PARTITION BY entity_id) AS name_count
            FROM entity_names
            ORDER BY entity_id, recent_count DESC, last_signed_on DESC NULLS LAST, contract_count DESC, name
        ) n ON n.entity_id = e2.id
        LEFT JOIN (
            SELECT entity_id,
                   count(*) FILTER (WHERE role = 'authority') AS authority_contracts,
                   coalesce(sum(price) FILTER (WHERE role = 'authority' AND price > 0), 0) AS authority_value,
                   count(*) FILTER (WHERE role = 'awardee') AS awardee_contracts,
                   coalesce(sum(price) FILTER (WHERE role = 'awardee' AND price > 0), 0) AS awardee_value,
                   min(signed_on) AS first_signed_on,
                   max(signed_on) AS last_signed_on
            -- once per contract and role, even if the entity is listed twice in it
            FROM (SELECT DISTINCT entity_id, role, contract_id, signed_on, price FROM current_parties) d
            GROUP BY entity_id
        ) t ON t.entity_id = e2.id
        WHERE e.id = e2.id
        """;

    // Entities no contract points to any more (for example after a NIF was corrected at the source).
    private const string RemoveOrphans = """
        DELETE FROM entities e
        WHERE NOT EXISTS (SELECT 1 FROM contract_parties p WHERE p.entity_id = e.id)
        """;

    public async Task<EntityBuildResult> RebuildAsync(CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var added = await Execute(connection, AddEntities, cancellationToken);
        var linked = await Execute(connection, LinkParties, cancellationToken);
        var removed = await Execute(connection, RemoveOrphans, cancellationToken);
        await Execute(connection, RebuildNames, cancellationToken);
        await Execute(connection, RebuildTotals, cancellationToken);

        var entities = await Count(connection, "SELECT count(*) FROM entities", cancellationToken);
        var names = await Count(connection, "SELECT count(*) FROM entity_names", cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return new EntityBuildResult(added, linked, entities, names, removed);
    }

    private static async Task<int> Execute(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<int> Count(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return (int)(long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }
}

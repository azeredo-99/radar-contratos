using Microsoft.EntityFrameworkCore;
using Radar.Api.Data;

namespace Radar.Api.Endpoints;

public sealed record EntitySummary(long Id, string? Name, string Country, string Identifier, int AuthorityContracts, int AwardeeContracts);

public sealed record NameView(string Name, int Contracts, DateOnly? FirstSignedOn, DateOnly? LastSignedOn);

public sealed record RoleTotals(int Contracts, decimal Value);

public sealed record YearRow(string Role, int Year, int Contracts, decimal Value);

public sealed record ProcedureRow(string Role, string? ProcedureType, int Contracts, decimal Value);

public sealed record CpvRow(string Role, string? CpvDivision, int Contracts, decimal Value);

public sealed record CounterpartRow(long EntityId, string? Name, int Contracts, decimal Value);

public sealed record SignalRow(string Role, string Signal, int Contracts);

public sealed record EntityView(
    long Id,
    string? Name,
    string Country,
    string Identifier,
    int NameCount,
    IReadOnlyList<NameView> Names,
    RoleTotals AsAuthority,
    RoleTotals AsAwardee,
    DateOnly? FirstSignedOn,
    DateOnly? LastSignedOn,
    IReadOnlyList<YearRow> ByYear,
    IReadOnlyList<ProcedureRow> ByProcedure,
    IReadOnlyList<CpvRow> ByCpvDivision,
    IReadOnlyList<CounterpartRow> TopAwardees,
    IReadOnlyList<CounterpartRow> TopAuthorities,
    IReadOnlyList<SignalRow> Signals);

public static class EntityEndpoints
{
    private const int CounterpartsShown = 10;

    public static void MapEntityEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/entities").WithTags("Entities");

        group.MapGet("", async Task<IResult> (string? q, int? limit, RadarDb db, CancellationToken ct) =>
        {
            var text = q?.Trim() ?? "";
            if (text.Length < 3)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["q"] = ["Type at least 3 characters of a name or a NIF."] });
            }

            var take = Math.Clamp(limit ?? 20, 1, 50);
            // The words in the order typed, with anything between them: «camara exemplo» finds
            // «Câmara Municipal de Exemplo». One LIKE pattern, so the trigram index is used.
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(w => w.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_"));
            var pattern = "%" + string.Join("%", words) + "%";
            var results = await db.Database.SqlQuery<EntitySummary>($"""
                SELECT e.id AS "Id", e.display_name AS "Name", e.country AS "Country", e.identifier AS "Identifier",
                       e.authority_contracts AS "AuthorityContracts", e.awardee_contracts AS "AwardeeContracts"
                FROM entities e
                WHERE e.identifier = {text}
                   OR e.id IN (SELECT entity_id FROM entity_names WHERE search_folded(name) LIKE search_folded({pattern}))
                ORDER BY e.authority_contracts + e.awardee_contracts DESC, e.id
                LIMIT {take}
                """).ToListAsync(ct);
            return TypedResults.Ok(results);
        })
        .WithSummary("Find contracting authorities and companies by any spelling of their name, ignoring accents, or by NIF.");

        group.MapGet("/{id:long}", async Task<IResult> (long id, RadarDb db, CancellationToken ct) =>
            await GetAsync(db, id, ct) is { } entity ? TypedResults.Ok(entity) : TypedResults.NotFound())
        .WithSummary("One entity: its spellings, totals by year and procedure, and the entities it deals with most.");
    }

    internal static async Task<EntityView?> GetAsync(RadarDb db, long id, CancellationToken ct)
    {
        var entity = await db.Entities.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct);
        if (entity is null)
        {
            return null;
        }

        var names = await db.EntityNames.AsNoTracking()
            .Where(n => n.EntityId == id)
            .OrderByDescending(n => n.ContractCount).ThenBy(n => n.Name)
            .Select(n => new NameView(n.Name, n.ContractCount, n.FirstSignedOn, n.LastSignedOn))
            .ToListAsync(ct);

        // CA-05: every spelling found is listed, however many there are.
        // Every total counts current contracts once per role, and only positive prices.
        var byYear = await db.Database.SqlQuery<YearRow>($"""
            SELECT role AS "Role", extract(year FROM signed_on)::int AS "Year", count(*)::int AS "Contracts",
                   coalesce(sum(price) FILTER (WHERE price > 0), 0) AS "Value"
            FROM (SELECT DISTINCT p.role, c.id, c.signed_on, c.price
                  FROM contract_parties p JOIN contracts c ON c.id = p.contract_id
                  WHERE p.entity_id = {id} AND c.missing_since_run_id IS NULL AND c.signed_on IS NOT NULL) d
            GROUP BY 1, 2 ORDER BY 2, 1
            """).ToListAsync(ct);

        var byProcedure = await db.Database.SqlQuery<ProcedureRow>($"""
            SELECT role AS "Role", procedure_type AS "ProcedureType", count(*)::int AS "Contracts",
                   coalesce(sum(price) FILTER (WHERE price > 0), 0) AS "Value"
            FROM (SELECT DISTINCT p.role, c.id, c.procedure_type, c.price
                  FROM contract_parties p JOIN contracts c ON c.id = p.contract_id
                  WHERE p.entity_id = {id} AND c.missing_since_run_id IS NULL) d
            GROUP BY 1, 2 ORDER BY 3 DESC
            """).ToListAsync(ct);

        var byCpv = await db.Database.SqlQuery<CpvRow>($"""
            SELECT role AS "Role", left(main_cpv, 2) AS "CpvDivision", count(*)::int AS "Contracts",
                   coalesce(sum(price) FILTER (WHERE price > 0), 0) AS "Value"
            FROM (SELECT DISTINCT p.role, c.id, c.main_cpv, c.price
                  FROM contract_parties p JOIN contracts c ON c.id = p.contract_id
                  WHERE p.entity_id = {id} AND c.missing_since_run_id IS NULL) d
            GROUP BY 1, 2 ORDER BY 3 DESC
            """).ToListAsync(ct);

        var signals = await db.Database.SqlQuery<SignalRow>($"""
            SELECT p.role AS "Role", s.signal AS "Signal", count(DISTINCT s.contract_id)::int AS "Contracts"
            FROM contract_parties p JOIN contract_signals s ON s.contract_id = p.contract_id
            WHERE p.entity_id = {id}
            GROUP BY 1, 2 ORDER BY 1, 2
            """).ToListAsync(ct);

        return new EntityView(
            entity.Id, entity.DisplayName, entity.Country, entity.Identifier, entity.NameCount, names,
            new RoleTotals(entity.AuthorityContracts, entity.AuthorityValue),
            new RoleTotals(entity.AwardeeContracts, entity.AwardeeValue),
            entity.FirstSignedOn, entity.LastSignedOn, byYear, byProcedure, byCpv,
            await CounterpartsAsync(db, id, "authority", ct),
            await CounterpartsAsync(db, id, "awardee", ct),
            signals);
    }

    /// <summary>
    /// The entities on the other side of this entity's contracts: its suppliers when it buys
    /// (<paramref name="ownRole"/> = authority), its clients when it sells. Individuals are never listed.
    /// </summary>
    private static Task<List<CounterpartRow>> CounterpartsAsync(RadarDb db, long id, string ownRole, CancellationToken ct) =>
        db.Database.SqlQuery<CounterpartRow>($"""
            SELECT o.entity_id AS "EntityId", e.display_name AS "Name", count(DISTINCT c.id)::int AS "Contracts",
                   coalesce(sum(c.price) FILTER (WHERE c.price > 0), 0) AS "Value"
            FROM contract_parties me
            JOIN contracts c ON c.id = me.contract_id AND c.missing_since_run_id IS NULL
            JOIN contract_parties o ON o.contract_id = me.contract_id AND o.role <> me.role AND o.entity_id IS NOT NULL
            JOIN entities e ON e.id = o.entity_id
            WHERE me.entity_id = {id} AND me.role = {ownRole}
            GROUP BY o.entity_id, e.display_name
            ORDER BY 3 DESC, 4 DESC
            LIMIT {CounterpartsShown}
            """).ToListAsync(ct);
}

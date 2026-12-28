using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Radar.Api.Data;

namespace Radar.Api.Endpoints;

public sealed record RunView(long Id, string Status, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt);

public sealed record YearFileView(int Year, int Contracts, DateTimeOffset LoadedAt, DateTimeOffset? SourceModifiedAt, string Sha1);

public sealed record SearchIndexView(DateTimeOffset IndexedAt, long Documents, long IndexedRunId);

public sealed record StatusView(
    RunView? LastRun,
    RunView? LastSuccessfulRun,
    long Contracts,
    IReadOnlyList<YearFileView> Years,
    SearchIndexView? Search,
    string Source,
    bool Alerts);

public sealed record QualityYear(int Year, int Read, int Rejected, IReadOnlyDictionary<string, int> Problems, IReadOnlyDictionary<string, int> Rejections);

public sealed record QualityView(
    IReadOnlyDictionary<string, string> Definitions,
    IReadOnlyDictionary<string, int> Totals,
    IReadOnlyList<QualityYear> Years);

public static class StatusEndpoints
{
    public const string DatasetPage = "https://dados.gov.pt/pt/datasets/contratos-publicos-portal-base-impic-contratos-de-2012-a-2026/";

    // What each data-quality code means, for the data-quality page (RF-10 style: say how it is counted).
    private static readonly Dictionary<string, string> Definitions = new()
    {
        ["awardee_missing_nif"] = "An awardee has «-» or nothing instead of a tax number.",
        ["awardee_invalid_nif"] = "An awardee's Portuguese tax number fails the check digit.",
        ["authority_invalid_nif"] = "A contracting authority's tax number is missing or fails the check digit.",
        ["no_awardee"] = "The contract lists no awardee.",
        ["no_authority"] = "The contract lists no contracting authority.",
        ["price_zero"] = "The contract price is zero.",
        ["price_negative"] = "The contract price is negative.",
        ["price_missing"] = "The contract has no price.",
        ["invalid_date"] = "A date could not be read; the field name follows the colon.",
        ["unexpected_shape"] = "A field had a type the parser did not expect; the field name follows the colon.",
        ["text_repaired"] = "A text (object, description or name) had broken encoding, such as «GonÃ§alo» or an unreadable dash, and was repaired; the raw JSON stays as published.",
        ["text_lost"] = "A text has «\uFFFD»: the character was lost before publication and cannot be restored.",
        ["duplicate_id"] = "The same contract id appeared twice in one file; the first one was kept.",
        ["missing_id"] = "A record had no usable contract id and was not loaded.",
        ["not_an_object"] = "An element of the file was not a record and was not loaded.",
    };

    public static void MapStatusEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/status", async (RadarDb db, [Microsoft.AspNetCore.Mvc.FromServices] Radar.Alerts.AlertOptions? alerts, CancellationToken ct) =>
        {
            var runs = db.IngestionRuns.AsNoTracking().OrderByDescending(r => r.Id);
            var years = await db.SourceFiles.AsNoTracking().OrderBy(f => f.Year)
                .Select(f => new YearFileView(f.Year, f.ContractCount, f.LoadedAt, f.SourceModifiedAt, f.Sha1))
                .ToListAsync(ct);
            var search = await db.SearchIndexState.AsNoTracking()
                .Select(s => new SearchIndexView(s.IndexedAt, s.DocumentCount, s.IndexedRunId))
                .FirstOrDefaultAsync(ct);

            return new StatusView(
                await runs.Select(r => new RunView(r.Id, r.Status, r.StartedAt, r.FinishedAt)).FirstOrDefaultAsync(ct),
                await runs.Where(r => r.Status == "succeeded").Select(r => new RunView(r.Id, r.Status, r.StartedAt, r.FinishedAt)).FirstOrDefaultAsync(ct),
                years.Sum(y => (long)y.Contracts),
                years,
                search,
                DatasetPage,
                alerts is not null);
        })
        .WithTags("Status")
        .WithSummary("When the data was last updated, from which files, and the state of the search index.");

        app.MapGet("/api/quality", async (RadarDb db, CancellationToken ct) =>
        {
            // The problems found when the version of each year now in the database was loaded.
            var files = await (
                from f in db.SourceFiles.AsNoTracking()
                join r in db.IngestionRunFiles.AsNoTracking() on new { RunId = f.LoadedRunId, f.Year } equals new { r.RunId, r.Year }
                orderby f.Year
                select r).ToListAsync(ct);

            var years = files.Select(f => new QualityYear(
                f.Year, f.ReadCount, f.Rejected, Counts(f.Problems), Counts(f.Rejections))).ToList();
            var totals = years.SelectMany(y => y.Problems.Concat(y.Rejections))
                .GroupBy(p => p.Key)
                .OrderByDescending(g => g.Sum(p => p.Value))
                .ToDictionary(g => g.Key, g => g.Sum(p => p.Value));

            return new QualityView(Definitions, totals, years);
        })
        .WithTags("Status")
        .WithSummary("Data-quality problems found in each yearly file, with what each one means.");
    }

    private static Dictionary<string, int> Counts(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, int>>(json) ?? [];
}

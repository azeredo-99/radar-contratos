using Microsoft.EntityFrameworkCore;
using Radar.Api.Data;
using Radar.Search;

namespace Radar.Api.Endpoints;

public sealed record SignalYearRow(int Year, int Evaluated, int Flagged);

/// <summary>
/// One signal (RF-10): how many contracts it looked at and how many it found, by year of signing.
/// The definition, threshold and limitations are written in the web app and in ADR-0008.
/// </summary>
public sealed record SignalSummary(string Code, int Evaluated, int Flagged, IReadOnlyList<SignalYearRow> ByYear);

public static class SignalEndpoints
{
    public static void MapSignalEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/signals").WithTags("Signals");

        group.MapGet("", async (RadarDb db, CancellationToken ct) =>
        {
            var rows = await db.Database.SqlQuery<StoredYear>($"""
                SELECT signal AS "Signal", year AS "Year", evaluated AS "Evaluated", flagged AS "Flagged"
                FROM signal_years ORDER BY signal, year
                """).ToListAsync(ct);
            return Signals.Codes.Select(code =>
            {
                var years = rows.Where(r => r.Signal == code).Select(r => new SignalYearRow(r.Year, r.Evaluated, r.Flagged)).ToList();
                return new SignalSummary(code, years.Sum(y => y.Evaluated), years.Sum(y => y.Flagged), years);
            }).ToList();
        })
        .WithSummary("Each signal with the number of contracts it looked at and found, by year of signing.");
    }

    private sealed record StoredYear(string Signal, int Year, int Evaluated, int Flagged);
}

using System.Text.Json.Nodes;
using Npgsql;
using Radar.Ingestion.Storage;
using Radar.Ingestion.Tests.Support;
using static Radar.Ingestion.Tests.Support.SampleContracts;

namespace Radar.Ingestion.Tests;

/// <summary>The signals of ADR-0008, computed from contracts loaded as the publisher shapes them.</summary>
[Collection(PostgresCollection.Name)]
public sealed class SignalBuilderTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const string ValueGoods = "Artigo 20.º, n.º 1, alínea d) do Código dos Contratos Públicos";
    private const string ValueWorks = "Artigo 19.º, alínea d) do Código dos Contratos Públicos";

    private NpgsqlDataSource db = null!;
    private long run;

    public async Task InitializeAsync() => db = await postgres.NewDatabaseAsync();

    public async Task DisposeAsync() => await db.DisposeAsync();

    private async Task<SignalBuildResult> Build(params JsonNode[] contracts)
    {
        run = await new RunLog(db).StartAsync("test", CancellationToken.None);
        await new ContractLoader(db).LoadAsync(run, 2026, Elements(contracts), CancellationToken.None);
        await new EntityBuilder(db).RebuildAsync(CancellationToken.None);
        return await new SignalBuilder(db).RebuildAsync(run, CancellationToken.None);
    }

    private static JsonObject Award(long id, decimal price, string decidedOn, string legalBasis = ValueGoods, string awardee = CompanyNif) =>
        Contract(id, price)
            .With("fundamentacao", legalBasis)
            .With("dataDecisaoAdjudicacao", decidedOn)
            .With("dataCelebracaoContrato", decidedOn)
            .With("adjudicatarios", new JsonArray(Party(awardee, "Empresa " + awardee)));

    private static JsonObject Tender(long id, params string[] bidders) =>
        Contract(id, 200_000m)
            .With("tipoprocedimento", "Concurso público")
            .With("fundamentacao", "Artigo 20.º, n.º 1, alínea b) do Código dos Contratos Públicos")
            .With("concorrentes", bidders.Length == 0 ? null : new JsonArray([.. bidders.Select(b => JsonValue.Create(b))]));

    [Fact]
    public async Task A_direct_award_after_earlier_ones_reached_the_limit_is_flagged()
    {
        await Build(
            Award(1, 12_000m, "2025-03-10"),
            Award(2, 8_000m, "2025-09-10"),
            Award(3, 5_000m, "2026-02-10"));

        Assert.Equal(new long[] { 3L }, await Flagged("direct_award_after_limit"));
        Assert.Equal(
            "20|20000|20000|2|2024|[2, 1]",
            await Scalar<string>("""
                SELECT concat_ws('|', details->>'article', details->>'limit', details->>'priorTotal', details->>'priorCount',
                                 details->>'fromYear', details->'priorContracts')
                FROM contract_signals WHERE contract_id = 3
                """));
    }

    [Fact]
    public async Task Works_have_their_own_limit()
    {
        await Build(
            Award(1, 25_000m, "2025-03-10", ValueWorks),
            Award(2, 5_000m, "2025-06-10", ValueWorks),
            Award(3, 29_000m, "2025-05-10", ValueGoods), // goods and services are counted apart
            Award(4, 5_000m, "2026-02-10", ValueWorks),
            Award(10, 25_000m, "2025-03-10", ValueWorks, OtherCompanyNif),
            Award(11, 4_000m, "2026-02-10", ValueWorks, OtherCompanyNif));

        // 4 follows 30 000 € of works. 11 follows 25 000 € of works, above the goods limit but not the
        // works one, and 3 is a goods contract, so the works before it don't count.
        Assert.Equal(new long[] { 4L }, await Flagged("direct_award_after_limit"));
    }

    [Fact]
    public async Task Only_the_economic_year_and_the_two_before_count()
    {
        await Build(
            Award(1, 30_000m, "2023-12-20"),
            Award(2, 1_000m, "2026-01-05"),
            Award(3, 30_000m, "2024-01-02"),
            Award(4, 1_000m, "2026-03-05"));

        // For the 2026 contracts the years are 2024 to 2026: contract 3 counts and contract 1 doesn't.
        // For contract 3, decided in 2024, contract 1 (2023) still counts.
        Assert.Equal(new long[] { 2L, 3L, 4L }, await Flagged("direct_award_after_limit"));
        Assert.Equal("30000", await Scalar<string>("SELECT details->>'priorTotal' FROM contract_signals WHERE contract_id = 2"));
    }

    [Fact]
    public async Task Awards_by_a_material_criterion_or_another_procedure_do_not_count()
    {
        await Build(
            Award(1, 50_000m, "2025-03-10", "Artigo 24.º, n.º 1, alínea e), subalínea ii) do Código dos Contratos Públicos"),
            Award(2, 50_000m, "2025-04-10").With("tipoprocedimento", "Consulta Prévia").With("fundamentacao", "Artigo 20.º, n.º 1, alínea c) do Código dos Contratos Públicos"),
            Award(3, 5_000m, "2026-02-10"),
            Award(4, 5_000m, "2026-03-10", "Artigo 24.º, n.º 1, alínea e), subalínea ii) do Código dos Contratos Públicos"));

        Assert.Empty(await Flagged("direct_award_after_limit"));
    }

    [Fact]
    public async Task Only_awards_decided_before_count_and_only_until_the_2026_revision()
    {
        await Build(
            Award(1, 25_000m, "2026-05-10"),
            Award(2, 1_000m, "2026-05-10"), // decided the same day: not before
            Award(3, 1_000m, "2026-10-05")); // after DL 177/2026 came into force: not evaluated

        Assert.Empty(await Flagged("direct_award_after_limit"));
        Assert.Equal(2, await Scalar<int>("SELECT evaluated FROM signal_years WHERE signal = 'direct_award_after_limit' AND year = 2026"));
    }

    [Fact]
    public async Task Individuals_never_take_part() // ADR-0004
    {
        await Build(
            Award(1, 25_000m, "2025-03-10", awardee: IndividualNif).With("adjudicatarios", new JsonArray(Party(IndividualNif, "Maria Exemplo Silva"))),
            Award(2, 5_000m, "2026-02-10", awardee: IndividualNif).With("adjudicatarios", new JsonArray(Party(IndividualNif, "Maria Exemplo Silva"))));

        Assert.Empty(await Flagged("direct_award_after_limit"));
        Assert.Equal(0, await Scalar<int>("SELECT coalesce(sum(evaluated), 0)::int FROM signal_years WHERE signal = 'direct_award_after_limit'"));
    }

    [Fact]
    public async Task A_public_tender_with_one_bidder_is_flagged()
    {
        await Build(
            Tender(1, $"{CompanyNif}-Exemplo Informática, Lda."),
            Tender(2, $"{CompanyNif}-Exemplo Informática, Lda.", $"{OtherCompanyNif}-Outra Empresa, S.A."),
            Tender(3), // no list of bidders: not evaluated
            Award(4, 5_000m, "2026-02-10").With("concorrentes", new JsonArray($"{CompanyNif}-Exemplo Informática, Lda.")));

        Assert.Equal(new long[] { 1L }, await Flagged("single_bid"));
        Assert.Equal("2|1", await Scalar<string>("SELECT concat_ws('|', evaluated, flagged) FROM signal_years WHERE signal = 'single_bid'"));
    }

    [Fact]
    public async Task Contracts_whose_signals_change_are_touched_for_the_index()
    {
        await Build(Tender(1, $"{CompanyNif}-Exemplo Informática, Lda."), Tender(2, "a", "b"));
        Assert.Equal(new long[] { 1L }, await Flagged("single_bid"));

        // A correction in the source: the tender had two bidders after all.
        await Scalar<object>("""UPDATE contracts SET raw = jsonb_set(raw, '{concorrentes}', '["a", "b"]') WHERE id = 1 RETURNING id""");
        var next = await new RunLog(db).StartAsync("test", CancellationToken.None);
        var changed = await new SignalBuilder(db).RebuildAsync(next, CancellationToken.None);

        Assert.Equal(1, changed.ContractsChanged);
        Assert.Equal(next, await Scalar<long>("SELECT touched_run_id FROM contracts WHERE id = 1"));
        Assert.Equal(run, await Scalar<long>("SELECT touched_run_id FROM contracts WHERE id = 2"));

        var last = await new RunLog(db).StartAsync("test", CancellationToken.None);
        Assert.Equal(0, (await new SignalBuilder(db).RebuildAsync(last, CancellationToken.None)).ContractsChanged);
    }

    private async Task<long[]> Flagged(string signal)
    {
        await using var command = db.CreateCommand("SELECT contract_id FROM contract_signals WHERE signal = $1 ORDER BY contract_id");
        command.Parameters.AddWithValue(signal);
        var ids = new List<long>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            ids.Add(reader.GetInt64(0));
        }

        return [.. ids];
    }

    private async Task<T> Scalar<T>(string sql)
    {
        await using var command = db.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync())!;
    }
}

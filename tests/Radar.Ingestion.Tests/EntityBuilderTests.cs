using System.Text.Json.Nodes;
using Npgsql;
using Radar.Ingestion.Storage;
using Radar.Ingestion.Tests.Support;
using static Radar.Ingestion.Tests.Support.SampleContracts;

namespace Radar.Ingestion.Tests;

[Collection(PostgresCollection.Name)]
public sealed class EntityBuilderTests(PostgresFixture postgres) : IAsyncLifetime
{
    private NpgsqlDataSource db = null!;
    private EntityBuilder builder = null!;

    public async Task InitializeAsync()
    {
        db = await postgres.NewDatabaseAsync();
        builder = new EntityBuilder(db);
    }

    public async Task DisposeAsync() => await db.DisposeAsync();

    private async Task Load(params JsonNode[] contracts)
    {
        var run = await new RunLog(db).StartAsync("test", CancellationToken.None);
        await new ContractLoader(db).LoadAsync(run, 2026, Elements(contracts), CancellationToken.None);
    }

    private static JsonObject AwardedTo(long id, string signedOn, params JsonObject[] awardees) =>
        Contract(id).With("dataCelebracaoContrato", signedOn).With("adjudicatarios", new JsonArray([.. awardees]));

    [Fact]
    public async Task One_entity_per_NIF_with_every_spelling()
    {
        await Load(
            AwardedTo(1, "2026-01-10", Party(CompanyNif, "EXEMPLO INFORMÁTICA, LDA")),
            AwardedTo(2, "2026-02-10", Party(CompanyNif, "Exemplo Informática, Lda.")),
            AwardedTo(3, "2026-03-10", Party(CompanyNif, "Exemplo Informática, Lda.")));

        var result = await builder.RebuildAsync(CancellationToken.None);

        Assert.Equal(2, result.Entities); // the company and the authority
        Assert.Equal(
            "Exemplo Informática, Lda.|2|3",
            await Scalar<string>($"SELECT concat_ws('|', display_name, name_count, awardee_contracts) FROM entities WHERE identifier = '{CompanyNif}'"));
        Assert.Equal(
            "EXEMPLO INFORMÁTICA, LDA:1,Exemplo Informática, Lda.:2",
            await Scalar<string>($"SELECT string_agg(name || ':' || contract_count, ',' ORDER BY convert_to(name, 'UTF8')) FROM entity_names n JOIN entities e ON e.id = n.entity_id WHERE identifier = '{CompanyNif}'"));
    }

    [Fact]
    public async Task The_display_name_is_the_spelling_used_most_in_the_last_two_years()
    {
        await Load(
            AwardedTo(1, "2015-01-10", Party(CompanyNif, "Nome Antigo, Lda.")),
            AwardedTo(2, "2015-02-10", Party(CompanyNif, "Nome Antigo, Lda.")),
            AwardedTo(3, "2015-03-10", Party(CompanyNif, "Nome Antigo, Lda.")),
            AwardedTo(4, "2026-01-10", Party(CompanyNif, "Nome Novo, S.A.")));

        await builder.RebuildAsync(CancellationToken.None);

        Assert.Equal("Nome Novo, S.A.", await DisplayName(CompanyNif));
    }

    [Fact]
    public async Task A_tie_goes_to_the_most_recent_spelling()
    {
        await Load(
            AwardedTo(1, "2026-01-10", Party(CompanyNif, "Primeiro, Lda.")),
            AwardedTo(2, "2026-05-10", Party(CompanyNif, "Segundo, Lda.")));

        await builder.RebuildAsync(CancellationToken.None);

        Assert.Equal("Segundo, Lda.", await DisplayName(CompanyNif));
    }

    [Fact]
    public async Task Individuals_and_awardees_without_a_NIF_never_become_entities() // ADR-0004
    {
        await Load(AwardedTo(1, "2026-01-10",
            Party(IndividualNif, "Pessoa Exemplo"),
            Party("-", "Outra Pessoa Exemplo"),
            Party("500000027", "NIF Errado, Lda.")));

        await builder.RebuildAsync(CancellationToken.None);

        Assert.Equal(1, await Scalar<long>("SELECT count(*) FROM entities")); // only the authority
        Assert.Equal(3, await Scalar<long>("SELECT count(*) FROM contract_parties WHERE role = 'awardee' AND entity_id IS NULL"));
        Assert.Equal(0, await Scalar<long>("SELECT count(*) FROM entity_names WHERE name LIKE '%Pessoa%'"));
    }

    [Fact]
    public async Task Foreign_identifiers_are_keyed_by_country()
    {
        await Load(
            AwardedTo(1, "2026-01-10", Party("B 12345678", "Empresa, S.L.", "ESP")),
            AwardedTo(2, "2026-02-10", Party("b12345678", "Empresa S.L.", "ESP")),
            AwardedTo(3, "2026-03-10", Party("B12345678", "Company Ltd", "GBR")));

        await builder.RebuildAsync(CancellationToken.None);

        Assert.Equal(
            "ESP:B12345678:2,GBR:B12345678:1",
            await Scalar<string>("SELECT string_agg(country || ':' || identifier || ':' || awardee_contracts, ',' ORDER BY country) FROM entities WHERE country <> 'PRT'"));
    }

    [Fact]
    public async Task Totals_count_positive_prices_and_both_roles()
    {
        await Load(
            AwardedTo(1, "2026-01-10", Party(CompanyNif, "Exemplo, Lda.")).With("precoContratual", 1000.0),
            AwardedTo(2, "2026-02-10", Party(CompanyNif, "Exemplo, Lda.")).With("precoContratual", 0.0),
            AwardedTo(3, "2026-03-10", Party(CompanyNif, "Exemplo, Lda.")).With("precoContratual", -50.0),
            Contract(4).With("adjudicante", new JsonArray(Party(CompanyNif, "Exemplo, Lda.")))
                .With("adjudicatarios", new JsonArray(Party(OtherCompanyNif, "Outra, S.A."))).With("precoContratual", 200.0));

        await builder.RebuildAsync(CancellationToken.None);

        Assert.Equal(
            "1:200:3:1000:2026-01-10:2026-03-10",
            await Scalar<string>($"SELECT concat_ws(':', authority_contracts, authority_value, awardee_contracts, awardee_value, first_signed_on, last_signed_on) FROM entities WHERE identifier = '{CompanyNif}'"));
    }

    [Fact]
    public async Task Ids_are_stable_and_totals_follow_changes()
    {
        await Load(AwardedTo(1, "2026-01-10", Party(CompanyNif, "Exemplo, Lda.")), AwardedTo(2, "2026-02-10", Party(CompanyNif, "Exemplo, Lda.")));
        await builder.RebuildAsync(CancellationToken.None);
        var id = await Scalar<long>($"SELECT id FROM entities WHERE identifier = '{CompanyNif}'");

        // Contract 2 is now awarded to another company, and contract 1 leaves the file.
        await Load(AwardedTo(2, "2026-02-10", Party(OtherCompanyNif, "Outra, S.A.")));
        var result = await builder.RebuildAsync(CancellationToken.None);

        Assert.Equal(id, await Scalar<long>($"SELECT id FROM entities WHERE identifier = '{CompanyNif}'"));
        Assert.Equal(0, await Scalar<int>($"SELECT awardee_contracts FROM entities WHERE identifier = '{CompanyNif}'"));
        Assert.Equal(1, await Scalar<int>($"SELECT awardee_contracts FROM entities WHERE identifier = '{OtherCompanyNif}'"));
        Assert.Equal(1, result.NewEntities);
    }

    [Fact]
    public async Task An_entity_no_contract_points_to_is_removed()
    {
        await Load(AwardedTo(1, "2026-01-10", Party(CompanyNif, "Exemplo, Lda.")));
        await builder.RebuildAsync(CancellationToken.None);

        await Load(AwardedTo(1, "2026-01-10", Party(OtherCompanyNif, "Outra, S.A.")));
        var result = await builder.RebuildAsync(CancellationToken.None);

        Assert.Equal(1, result.RemovedEntities);
        Assert.False(await Scalar<bool>($"SELECT EXISTS (SELECT 1 FROM entities WHERE identifier = '{CompanyNif}')"));
    }

    [Fact]
    public async Task Rebuilding_twice_gives_the_same_result()
    {
        await Load(AwardedTo(1, "2026-01-10", Party(CompanyNif, "A, Lda.")), AwardedTo(2, "2026-02-10", Party(CompanyNif, "B, Lda.")));
        await builder.RebuildAsync(CancellationToken.None);
        var before = await Snapshot();

        var again = await builder.RebuildAsync(CancellationToken.None);

        Assert.Equal((0, 0), (again.NewEntities, again.LinkedParties));
        Assert.Equal(before, await Snapshot());
    }

    private Task<string> DisplayName(string nif) => Scalar<string>($"SELECT display_name FROM entities WHERE identifier = '{nif}'");

    private Task<string> Snapshot() => Scalar<string>("""
        SELECT concat_ws('/',
            (SELECT md5(string_agg(e::text, ',' ORDER BY id)) FROM entities e),
            (SELECT md5(string_agg(n::text, ',' ORDER BY entity_id, name)) FROM entity_names n))
        """);

    private async Task<T> Scalar<T>(string sql)
    {
        await using var command = db.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync())!;
    }
}

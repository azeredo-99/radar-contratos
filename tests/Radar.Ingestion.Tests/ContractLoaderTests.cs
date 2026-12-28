using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Radar.Ingestion.Storage;
using Radar.Ingestion.Tests.Support;
using static Radar.Ingestion.Tests.Support.SampleContracts;

namespace Radar.Ingestion.Tests;

[Collection(PostgresCollection.Name)]
public sealed class ContractLoaderTests(PostgresFixture postgres) : IAsyncLifetime
{
    private NpgsqlDataSource db = null!;
    private ContractLoader loader = null!;
    private RunLog runs = null!;

    public async Task InitializeAsync()
    {
        db = await postgres.NewDatabaseAsync();
        loader = new ContractLoader(db);
        runs = new RunLog(db);
    }

    public async Task DisposeAsync() => await db.DisposeAsync();

    private async Task<YearLoadResult> Load(params JsonNode[] contracts) => await Load(2026, contracts);

    private async Task<YearLoadResult> Load(int year, params JsonNode[] contracts)
    {
        var run = await runs.StartAsync("test", CancellationToken.None);
        return await loader.LoadAsync(run, year, Elements(contracts), CancellationToken.None);
    }

    [Fact]
    public async Task Inserts_contracts_and_their_parties()
    {
        var result = await Load(Contract(1), Contract(2).With("adjudicatarios", new JsonArray(Party("-", "Pessoa Exemplo"))));

        Assert.Equal((2, 2, 0, 0), (result.ReadCount, result.Inserted, result.Updated, result.Unchanged));
        Assert.Equal(1, result.Problems[Parsing.Problem.AwardeeMissingNif]);

        Assert.Equal(
            "1|72210000-0|9000|Ajuste Direto Regime Geral",
            await Scalar<string>("SELECT concat_ws('|', id, main_cpv, price, procedure_type) FROM contracts WHERE id = 1"));
        Assert.Equal(
            "authority:600000010:valid:f,awardee:500000026:valid:f",
            await Scalar<string>("SELECT string_agg(concat_ws(':', role, nif, nif_status, is_individual), ',' ORDER BY role) FROM contract_parties WHERE contract_id = 1"));
        Assert.Equal(
            "awardee::missing:t",
            await Scalar<string>("SELECT concat_ws(':', role, coalesce(nif, ''), nif_status, is_individual) FROM contract_parties WHERE contract_id = 2 AND role = 'awardee'"));
    }

    [Fact]
    public async Task Loading_the_same_file_again_changes_nothing() // CA-01
    {
        JsonNode[] file = [Contract(1), Contract(2), Contract(3)];
        await Load(file);
        var before = await Snapshot();

        var again = await Load(file);

        Assert.Equal((0, 0, 3, 0, 0), (again.Inserted, again.Updated, again.Unchanged, again.Missing, again.FieldChanges));
        Assert.Equal(before, await Snapshot());
    }

    [Fact]
    public async Task A_cancelled_load_leaves_the_previous_data_as_it_was() // CA-02
    {
        await Load(Contract(1), Contract(2));
        var before = await Snapshot();

        using var cancel = new CancellationTokenSource();
        var run = await runs.StartAsync("test", CancellationToken.None);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loader.LoadAsync(
            run, 2026, CancelAfter(2, cancel, Contract(1).With("precoContratual", 1.0), Contract(2), Contract(3), Contract(4)), cancel.Token));

        Assert.Equal(before, await Snapshot());

        // Starting again ends in the same state as an uninterrupted load.
        var retry = await Load(Contract(1).With("precoContratual", 1.0), Contract(2), Contract(3), Contract(4));
        Assert.Equal((2, 1, 1), (retry.Inserted, retry.Updated, retry.Unchanged));
    }

    [Fact]
    public async Task A_changed_contract_is_updated_and_the_change_recorded() // CA-03
    {
        await Load(Contract(1, price: 9000m));

        var result = await Load(Contract(1, price: 9500m));

        Assert.Equal((0, 1, 1), (result.Inserted, result.Updated, result.FieldChanges));
        Assert.Equal(9500m, await Scalar<decimal>("SELECT price FROM contracts WHERE id = 1"));
        Assert.Equal(
            "precoContratual|9000|9500",
            await Scalar<string>("SELECT concat_ws('|', field, old_value, new_value) FROM contract_changes WHERE contract_id = 1"));
    }

    [Fact]
    public async Task Parties_of_a_changed_contract_are_replaced()
    {
        await Load(Contract(1));

        await Load(Contract(1).With("adjudicatarios", new JsonArray(Party(OtherCompanyNif, "Outra, S.A."), Party(CompanyNif, "Exemplo, Lda."))));

        Assert.Equal(
            "0:510000037,1:500000026",
            await Scalar<string>("SELECT string_agg(position || ':' || nif, ',' ORDER BY position) FROM contract_parties WHERE contract_id = 1 AND role = 'awardee'"));
    }

    [Fact]
    public async Task A_contract_that_leaves_the_file_is_marked_missing_and_kept()
    {
        await Load(Contract(1), Contract(2));

        var without = await Load(Contract(1));
        Assert.Equal(1, without.Missing);
        Assert.Equal(2, await Scalar<long>("SELECT count(*) FROM contracts"));
        Assert.True(await Scalar<bool>("SELECT missing_since_run_id IS NOT NULL FROM contracts WHERE id = 2"));

        var back = await Load(Contract(1), Contract(2));
        Assert.Equal((0, 1), (back.Missing, back.Reappeared));
        Assert.True(await Scalar<bool>("SELECT missing_since_run_id IS NULL FROM contracts WHERE id = 2"));
    }

    [Fact]
    public async Task A_contract_moved_to_another_year_is_not_marked_missing()
    {
        await Load(2025, Contract(1).With("Ano", 2025), Contract(2).With("Ano", 2025));
        await Load(2026, Contract(2).With("Ano", 2025)); // same JSON, now in the 2026 file

        var old = await Load(2025, Contract(1).With("Ano", 2025));

        Assert.Equal(0, old.Missing);
        Assert.Equal(2026, await Scalar<int>("SELECT source_year FROM contracts WHERE id = 2"));
    }

    [Fact]
    public async Task Duplicates_and_unreadable_elements_are_rejected_and_counted()
    {
        var result = await Load(Contract(1), Contract(1).With("precoContratual", 1.0), Contract(2).With("idcontrato", null), JsonValue.Create(5)!);

        Assert.Equal((4, 3, 1), (result.ReadCount, result.Rejected, result.Inserted));
        Assert.Equal(1, result.Rejections[ContractLoader.RejectDuplicateId]);
        Assert.Equal(1, result.Rejections[Parsing.ContractParser.RejectMissingId]);
        Assert.Equal(1, result.Rejections[Parsing.ContractParser.RejectNotAnObject]);
        Assert.Equal(9000m, await Scalar<decimal>("SELECT price FROM contracts WHERE id = 1")); // first one wins
    }

    [Fact]
    public async Task A_newer_parser_rereads_stored_contracts_without_recording_a_change()
    {
        var file = Contract(1).With("objectoContrato", "Consultoria \u0096 2024/25")
            .With("adjudicatarios", new JsonArray(Party(CompanyNif, "GonÃ§alo Exemplo, Lda.")));
        await Load(file);

        // As if the contract had been loaded by version 1, before the text was cleaned.
        await Execute("""
            UPDATE contracts SET parse_version = 1, object = 'Consultoria ' || chr(150) || ' 2024/25', problems = '{}';
            UPDATE contract_parties SET name = 'GonÃ§alo Exemplo, Lda.' WHERE role = 'awardee';
            """);
        var changedBefore = await Scalar<long>("SELECT changed_run_id FROM contracts WHERE id = 1");

        var result = await Load(file);

        Assert.Equal((0, 0, 1, 1, 0), (result.Inserted, result.Updated, result.Unchanged, result.Reparsed, result.FieldChanges));
        Assert.Equal(
            $"Consultoria – 2024/25|{Parsing.ContractParser.Version}|{{text_repaired}}",
            await Scalar<string>("SELECT concat_ws('|', object, parse_version, problems) FROM contracts WHERE id = 1"));
        Assert.Equal("Gonçalo Exemplo, Lda.", await Scalar<string>("SELECT name FROM contract_parties WHERE contract_id = 1 AND role = 'awardee'"));
        Assert.Equal(changedBefore, await Scalar<long>("SELECT changed_run_id FROM contracts WHERE id = 1"));
        Assert.Equal(0L, await Scalar<long>("SELECT count(*) FROM contract_changes"));
        Assert.True(await Scalar<bool>("SELECT touched_run_id > changed_run_id FROM contracts WHERE id = 1")); // reindexed

        // A third load with the same parser has nothing left to do.
        var before = await Snapshot();
        await Load(file);
        Assert.Equal(before, await Snapshot());
    }

    [Fact]
    public async Task Years_with_contracts_from_an_older_parser_are_listed()
    {
        await Load(2025, Contract(1));
        await Load(2026, Contract(2));
        Assert.Empty(await runs.OutdatedYearsAsync(Parsing.ContractParser.Version, CancellationToken.None));

        await Execute("UPDATE contracts SET parse_version = 1 WHERE id = 1");

        Assert.Equal([2025], await runs.OutdatedYearsAsync(Parsing.ContractParser.Version, CancellationToken.None));
    }

    [Fact]
    public async Task Migrations_are_applied_once()
    {
        var again = await new SchemaMigrator(db, NullLogger<SchemaMigrator>.Instance).MigrateAsync(CancellationToken.None);

        Assert.Empty(again);
    }

    private async Task<string> Snapshot() => await Scalar<string>("""
        SELECT concat_ws('/',
            (SELECT md5(coalesce(string_agg(c::text, ',' ORDER BY id), '')) FROM contracts c),
            (SELECT md5(coalesce(string_agg(p::text, ',' ORDER BY contract_id, role, position), '')) FROM contract_parties p),
            (SELECT count(*) FROM contract_changes))
        """);

    private async Task Execute(string sql)
    {
        await using var command = db.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<T> Scalar<T>(string sql)
    {
        await using var command = db.CreateCommand(sql);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    private static async IAsyncEnumerable<JsonElement> CancelAfter(
        int count, CancellationTokenSource cancel, params JsonNode[] contracts)
    {
        var sent = 0;
        foreach (var contract in contracts)
        {
            if (sent++ == count)
            {
                await cancel.CancelAsync();
            }

            await Task.Yield();
            yield return JsonSerializer.SerializeToElement(contract);
        }
    }
}

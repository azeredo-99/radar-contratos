using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Radar.Ingestion;
using Radar.Ingestion.Tests.Support;
using static Radar.Ingestion.Tests.Support.SampleContracts;

namespace Radar.Api.Tests.Support;

/// <summary>
/// The API over a small, fixed set of contracts, loaded and indexed the way production does it.
/// The tests only read, so they share one copy.
/// </summary>
public sealed class ApiFixture(SearchFixture search) : IAsyncDisposable
{
    public const string IndividualName = "Maria Individual Exemplo";
    public const string NoNifName = "João Sem Número";
    public const string RoadsCompanyNif = "503000035";

    private readonly string directory = Path.Combine(Path.GetTempPath(), "radar-api-tests", Guid.NewGuid().ToString("N"));
    private WebApplicationFactory<Program> factory = null!;

    public HttpClient Client { get; private set; } = null!;
    public string ConnectionString { get; private set; } = "";

    public async Task InitializeAsync()
    {
        ConnectionString = await search.NewDatabaseAsync();
        await using (var dataSource = NpgsqlDataSource.Create(ConnectionString))
        {
            await SearchFixture.IngestAsync(dataSource,
                new LocalSourceFile(2025, Zip(directory, 2025, Roads())),
                new LocalSourceFile(2026, Zip(directory, 2026, Computers(), Legal(), Cleaning())));
            await search.Indexer(dataSource, "api-contracts", out _).RebuildAsync(CancellationToken.None);
        }

        factory = Factory(perMinute: 100_000);
        Client = factory.CreateClient();
    }

    /// <summary>A separate copy of the API, for tests that need their own settings.</summary>
    public WebApplicationFactory<Program> Factory(int perMinute) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(web => web
            .UseEnvironment("Testing")
            .UseSetting("ConnectionStrings:Radar", ConnectionString)
            .UseSetting("Search:ElasticsearchUrl", search.ElasticsearchUrl.ToString())
            .UseSetting("Search:Alias", "api-contracts")
            .UseSetting("RateLimit:PerMinute", perMinute.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await factory.DisposeAsync();
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Contract 1: the default sample, a computer maintenance contract in Barcelos.</summary>
    public static JsonObject Computers() => Contract(1);

    /// <summary>Contract 2: road works in Maia, signed in 2025, by a public tender with one bidder.</summary>
    public static JsonObject Roads() => Contract(2, 250_000m)
        .With("objectoContrato", "Reparação de estradas municipais")
        .With("descContrato", "Pavimentação da rede viária")
        .With("tipoprocedimento", "Concurso público")
        .With("adjudicatarios", new JsonArray(Party(RoadsCompanyNif, "Construções Exemplo, S.A.")))
        .With("concorrentes", new JsonArray($"{RoadsCompanyNif}-Construções Exemplo, S.A."))
        .With("CPV", new JsonArray(new JsonObject { ["cpvID"] = "45233140-2", ["cpvdescricao"] = "Obras de estradas", ["CPVObjeto"] = "Principal" }))
        .With("localExecucao", new JsonArray("Portugal, Porto, Maia"))
        .With("dataCelebracaoContrato", "2025-06-10")
        .With("dataPublicacao", "2025-06-12")
        .With("Ano", 2025);

    /// <summary>Contract 3: legal advice from an individual, who was also listed as a bidder.</summary>
    public static JsonObject Legal() => Contract(3, 4_500m)
        .With("objectoContrato", "Consultoria jurídica")
        .With("descContrato", "Apoio jurídico ao executivo")
        .With("adjudicatarios", new JsonArray(Party(IndividualNif, IndividualName)))
        .With("concorrentes", new JsonArray($"{IndividualNif}-{IndividualName}"));

    /// <summary>Contract 4: cleaning, awarded to someone published without a tax number.</summary>
    public static JsonObject Cleaning() => Contract(4, 1_200m)
        .With("objectoContrato", "Limpeza de instalações")
        .With("descContrato", "Serviço de limpeza")
        .With("adjudicatarios", new JsonArray(Party("-", NoNifName)));
}

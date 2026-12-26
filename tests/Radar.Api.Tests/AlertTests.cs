using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Radar.Alerts;
using Radar.Api.Tests.Support;
using Radar.Ingestion;
using Radar.Search;
using static Radar.Ingestion.Tests.Support.SampleContracts;

namespace Radar.Api.Tests;

/// <summary>
/// Alerts end to end: real ingestion runs, the real index, and a mailer that records instead of sending.
/// Each test gets its own database and index, because runs and alerts change them.
/// </summary>
[Collection(SearchCollection.Name)]
public sealed partial class AlertTests(SearchFixture search) : IAsyncLifetime
{
    private const string SigningKey = "test-signing-key-0123456789-0123456789";

    private readonly string directory = Path.Combine(Path.GetTempPath(), "radar-alert-tests", Guid.NewGuid().ToString("N"));
    private readonly string alias = $"alerts-{Guid.NewGuid():N}";
    private readonly RecordingMailer mailer = new();
    private readonly AlertOptions options = new() { SigningKey = SigningKey, PublicUrl = new("https://radar.test"), ApiUrl = new("https://api.radar.test") };
    private readonly List<JsonObject> published = [];
    private NpgsqlDataSource dataSource = null!;
    private ContractIndexer indexer = null!;
    private ContractSearch contractSearch = null!;
    private string connectionString = "";

    public async Task InitializeAsync()
    {
        connectionString = await search.NewDatabaseAsync();
        dataSource = NpgsqlDataSource.Create(connectionString);
        indexer = search.Indexer(dataSource, alias, out var client);
        contractSearch = new ContractSearch(client, new SearchOptions { ElasticsearchUrl = search.ElasticsearchUrl, Alias = alias });

        // Run 1: what is already there when the alert is created.
        await PublishAsync(Computers(1), Cleaning(4, "Limpeza de instalações"));
    }

    public async Task DisposeAsync()
    {
        await dataSource.DisposeAsync();
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task An_alert_email_lists_exactly_the_new_contracts_that_match()
    {
        var alert = await ConfirmedAlertAsync("q=limpeza");

        // Run 2: one new match, one new contract that doesn't match, and an old match that changed.
        var run = await PublishAsync(Cleaning(10, "Limpeza de escolas"), Computers(11), Cleaning(4, "Limpeza de instalações", price: 1_500m));
        var result = await Sender().SendForRunAsync(run, CancellationToken.None);

        Assert.Equal(1, result.Sent);
        var email = Assert.Single(mailer.Sent);
        Assert.Equal("ana@exemplo.pt", email.To);
        Assert.Equal(new long[] { 10 }, ContractIds(email));
        Assert.Contains("Câmara Municipal de Exemplo → Limpezas Exemplo, Lda.", email.Text);
        Assert.StartsWith("1 contrato novo: «limpeza»", email.Subject);
        Assert.Contains($"https://radar.test/alertas/gerir#{alert.Id}.", email.Text);
        Assert.StartsWith($"https://api.radar.test/api/alerts/unsubscribe?token={alert.Id}.", email.OneClickUnsubscribe!.ToString());
    }

    [Fact]
    public async Task A_run_sends_an_alert_at_most_once()
    {
        await ConfirmedAlertAsync("q=limpeza");
        var run = await PublishAsync(Cleaning(10, "Limpeza de escolas"));

        await Sender().SendForRunAsync(run, CancellationToken.None);
        var again = await Sender().SendForRunAsync(run, CancellationToken.None);

        Assert.Single(mailer.Sent);
        Assert.Equal(0, again.Sent);
        Assert.Equal(0, again.Alerts);
    }

    [Fact]
    public async Task A_delivery_claimed_by_a_stopped_attempt_is_not_sent_again()
    {
        var alert = await ConfirmedAlertAsync("q=limpeza");
        var run = await PublishAsync(Cleaning(10, "Limpeza de escolas"));

        // As if the worker had stopped after claiming the delivery: the email may have gone out.
        Assert.True(await Store().ClaimAsync(alert.Id, run, CancellationToken.None));
        var result = await Sender().SendForRunAsync(run, CancellationToken.None);

        Assert.Empty(mailer.Sent);
        Assert.Equal(0, result.Alerts);

        // Nothing is lost: the next run's email includes this run's contracts.
        var next = await PublishAsync(Cleaning(12, "Limpeza urbana"));
        await Sender().SendForRunAsync(next, CancellationToken.None);
        Assert.Equal(new long[] { 10, 12 }, ContractIds(Assert.Single(mailer.Sent)).Order());
    }

    [Fact]
    public async Task No_email_when_nothing_new_matches()
    {
        await ConfirmedAlertAsync("q=limpeza");
        var run = await PublishAsync(Computers(11));

        var result = await Sender().SendForRunAsync(run, CancellationToken.None);

        Assert.Empty(mailer.Sent);
        Assert.Equal(1, result.NothingNew);
    }

    [Fact]
    public async Task After_a_failed_send_the_next_email_includes_the_missed_contracts()
    {
        await ConfirmedAlertAsync("q=limpeza");
        var failedRun = await PublishAsync(Cleaning(10, "Limpeza de escolas"));
        mailer.Fail = true;
        Assert.Equal(1, (await Sender().SendForRunAsync(failedRun, CancellationToken.None)).Failed);

        mailer.Fail = false;
        var run = await PublishAsync(Cleaning(12, "Limpeza urbana"));
        await Sender().SendForRunAsync(run, CancellationToken.None);

        Assert.Equal(new long[] { 10, 12 }, ContractIds(Assert.Single(mailer.Sent)).Order());
        Assert.StartsWith("2 contratos novos", mailer.Sent[0].Subject);
    }

    [Fact]
    public async Task Unconfirmed_alerts_get_no_email_and_are_deleted_after_a_week()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var store = Store(clock);
        var (_, id, _) = await store.CreateAsync("ana@exemplo.pt", "q=limpeza", CancellationToken.None);
        var run = await PublishAsync(Cleaning(10, "Limpeza de escolas"));

        await Sender(store).SendForRunAsync(run, CancellationToken.None);
        Assert.Empty(mailer.Sent);
        Assert.NotNull(await store.FindAsync(id, CancellationToken.None));

        clock.Advance(TimeSpan.FromDays(8));
        Assert.Equal(1, (await Sender(store).SendForRunAsync(run, CancellationToken.None)).UnconfirmedDeleted);
        Assert.Null(await store.FindAsync(id, CancellationToken.None));
    }

    [Fact]
    public async Task Long_lists_are_cut_and_link_to_the_search()
    {
        await ConfirmedAlertAsync("q=limpeza");
        options.MaxContractsPerEmail = 2;
        var run = await PublishAsync(Cleaning(10, "Limpeza A"), Cleaning(12, "Limpeza B"), Cleaning(13, "Limpeza C"));

        await Sender().SendForRunAsync(run, CancellationToken.None);

        var email = Assert.Single(mailer.Sent);
        Assert.Equal(2, ContractIds(email).Length);
        Assert.Contains("Mais 1 contrato na pesquisa: https://radar.test/?q=limpeza&sort=newest", email.Text);
        Assert.StartsWith("3 contratos novos", email.Subject);
    }

    [Fact]
    public async Task Links_in_emails_are_encoded()
    {
        await ConfirmedAlertAsync("q=limpeza de escolas&district=Braga");
        options.MaxContractsPerEmail = 1;
        var run = await PublishAsync(Cleaning(10, "Limpeza de escolas"), Cleaning(12, "Limpeza das escolas"));

        await Sender().SendForRunAsync(run, CancellationToken.None);

        Assert.Contains("https://radar.test/?q=limpeza%20de%20escolas&district=Braga&sort=newest", Assert.Single(mailer.Sent).Text);
    }

    [Fact]
    public async Task Names_from_the_data_are_escaped_in_the_html()
    {
        await ConfirmedAlertAsync("q=limpeza");
        var run = await PublishAsync(Cleaning(10, "Limpeza <script>alert(1)</script> & co"));

        await Sender().SendForRunAsync(run, CancellationToken.None);

        var html = Assert.Single(mailer.Sent).Html;
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
    }

    [Fact]
    public async Task A_search_is_described_in_words()
    {
        var store = Store();
        var authority = await EntityIdAsync(AuthorityNif);
        var (query, errors) = ContractQueryParser.Parse($"q=refeições&district=Braga&cpv=55&minPrice=1000&from=2025-01-01&authority={authority}");
        Assert.Empty(errors);

        var description = await AlertEmails.DescribeAsync(query, id => store.EntityNameAsync(id, CancellationToken.None));

        Assert.Equal("«refeições» · entidade adjudicante: Câmara Municipal de Exemplo · Braga · Hotelaria, restauração e refeições · a partir de 1 000,00 € · celebrados desde 01/01/2025", description);
    }

    [Fact]
    public async Task The_api_creates_confirms_shows_and_cancels_an_alert()
    {
        await using var factory = Api();
        using var client = factory.CreateClient();

        var created = await client.PostAsJsonAsync("/api/alerts", new { email = "Ana@Exemplo.PT", query = "?district=Braga&q=limpeza&page=3" });
        Assert.Equal(HttpStatusCode.Accepted, created.StatusCode);

        var confirmation = Assert.Single(mailer.Sent);
        Assert.Equal("Ana@exemplo.pt", confirmation.To);
        Assert.Equal("Confirme o alerta: «limpeza» · Braga", confirmation.Subject);
        var token = ConfirmLink().Match(confirmation.Text).Groups[1].Value;

        var confirmed = await client.PostAsJsonAsync("/api/alerts/confirm", new { token });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var view = await confirmed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(view.GetProperty("confirmed").GetBoolean());
        Assert.Equal("q=limpeza&district=Braga", view.GetProperty("query").GetString());
        Assert.Equal("A•••@exemplo.pt", view.GetProperty("email").GetString());

        // A confirmation link works once.
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/alerts/confirm", new { token })).StatusCode);

        var manage = new AlertTokens(options).Manage(view.GetProperty("id").GetInt64());
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/alerts/manage", new { token = manage })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/alerts/manage", new { token = manage[..^1] + (manage[^1] == 'A' ? 'B' : 'A') })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync("/api/alerts/cancel", new { token = manage })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/alerts/manage", new { token = manage })).StatusCode);
    }

    [Fact]
    public async Task Asking_twice_sends_one_confirmation_and_says_the_same()
    {
        await using var factory = Api();
        using var client = factory.CreateClient();

        var first = await client.PostAsJsonAsync("/api/alerts", new { email = "ana@exemplo.pt", query = "q=limpeza" });
        var second = await client.PostAsJsonAsync("/api/alerts", new { email = "ana@exemplo.pt", query = "q=limpeza" });

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await second.Content.ReadAsStringAsync());
        Assert.Single(mailer.Sent);
    }

    [Theory]
    [InlineData("not-an-email", "q=limpeza", "email")]
    [InlineData("Ana <ana@exemplo.pt>", "q=limpeza", "email")]
    [InlineData("ana@localhost", "q=limpeza", "email")]
    [InlineData("ana@exemplo.pt", "", "query")]
    [InlineData("ana@exemplo.pt", "sort=newest&page=2", "query")]
    [InlineData("ana@exemplo.pt", "q=limpeza&minPrice=muito", "minPrice")]
    [InlineData("ana@exemplo.pt", "minPrice=500&maxPrice=100", "minPrice")]
    public async Task The_api_rejects_bad_requests(string email, string query, string field)
    {
        await using var factory = Api();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/alerts", new { email, query });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), await response.Content.ReadAsStringAsync());
        Assert.Empty(mailer.Sent);
    }

    [Fact]
    public async Task An_address_has_a_limit_of_alerts()
    {
        await using var factory = Api(("Alerts:MaxAlertsPerAddress", "2"));
        using var client = factory.CreateClient();

        foreach (var q in new[] { "limpeza", "papel" })
        {
            Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/alerts", new { email = "ana@exemplo.pt", query = $"q={q}" })).StatusCode);
        }

        var third = await client.PostAsJsonAsync("/api/alerts", new { email = "ana@exemplo.pt", query = "q=estradas" });
        Assert.Equal(HttpStatusCode.BadRequest, third.StatusCode);
    }

    [Fact]
    public async Task Asking_for_alerts_has_its_own_rate_limit()
    {
        await using var factory = Api(("RateLimit:AlertsPerHour", "2"));
        using var client = factory.CreateClient();

        var statuses = new List<HttpStatusCode>();
        foreach (var q in new[] { "a", "b", "c" })
        {
            statuses.Add((await client.PostAsJsonAsync("/api/alerts", new { email = "ana@exemplo.pt", query = $"q={q}" })).StatusCode);
        }

        Assert.Equal(new[] { HttpStatusCode.Accepted, HttpStatusCode.Accepted, HttpStatusCode.TooManyRequests }, statuses);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/status")).StatusCode);
    }

    [Fact]
    public async Task When_the_confirmation_cannot_be_sent_the_request_can_be_retried_at_once()
    {
        await using var factory = Api();
        using var client = factory.CreateClient();

        mailer.Fail = true;
        var failed = await client.PostAsJsonAsync("/api/alerts", new { email = "ana@exemplo.pt", query = "q=limpeza" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);

        mailer.Fail = false;
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/alerts", new { email = "ana@exemplo.pt", query = "q=limpeza" })).StatusCode);
        Assert.Single(mailer.Sent);
    }

    [Fact]
    public async Task One_click_unsubscribe_deletes_the_alert()
    {
        var alert = await ConfirmedAlertAsync("q=limpeza");
        await using var factory = Api();
        using var client = factory.CreateClient();
        var token = new AlertTokens(options).Manage(alert.Id);

        var response = await client.PostAsync(
            $"/api/alerts/unsubscribe?token={Uri.EscapeDataString(token)}",
            new FormUrlEncodedContent([new("List-Unsubscribe", "One-Click")]));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(await Store().FindAsync(alert.Id, CancellationToken.None));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/alerts/unsubscribe?token=1.forged", null)).StatusCode);
    }

    [Fact]
    public async Task The_status_says_whether_alerts_are_on()
    {
        await using var on = Api();
        Assert.True((await on.CreateClient().GetFromJsonAsync<JsonElement>("/api/status")).GetProperty("alerts").GetBoolean());

        await using var off = Api(("Alerts:SigningKey", ""));
        using var client = off.CreateClient();
        Assert.False((await client.GetFromJsonAsync<JsonElement>("/api/status")).GetProperty("alerts").GetBoolean());
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/alerts", new { email = "ana@exemplo.pt", query = "q=a" })).StatusCode);
    }

    [Theory]
    [InlineData("ana@exemplo.pt", "ana@exemplo.pt")]
    [InlineData("  Ana.Silva@Exemplo.PT ", "Ana.Silva@exemplo.pt")]
    [InlineData("ana silva@exemplo.pt", null)]
    [InlineData("@exemplo.pt", null)]
    [InlineData("ana@", null)]
    public void Addresses_are_checked_for_form(string input, string? expected) =>
        Assert.Equal(expected, SmtpAlertMailer.Normalise(input));

    private async Task<Alert> ConfirmedAlertAsync(string query, string email = "ana@exemplo.pt")
    {
        var store = Store();
        var (outcome, _, token) = await store.CreateAsync(email, ContractQueryParser.Normalise(query), CancellationToken.None);
        Assert.Equal(CreateOutcome.SendConfirmation, outcome);
        return (await store.ConfirmAsync(token!, CancellationToken.None))!;
    }

    /// <summary>Publishes the 2026 file with every contract so far plus these, ingests it and indexes it.</summary>
    private async Task<long> PublishAsync(params JsonObject[] contracts)
    {
        foreach (var contract in contracts)
        {
            published.RemoveAll(c => c["idcontrato"]!.GetValue<string>() == contract["idcontrato"]!.GetValue<string>());
            published.Add(contract);
        }

        var summary = await SearchFixture.IngestAsync(dataSource, new LocalSourceFile(2026, Zip(directory, 2026, [.. published])));
        await indexer.IndexChangesAsync(CancellationToken.None);
        return summary.RunId!.Value;
    }

    private AlertStore Store(TimeProvider? time = null) => new(dataSource, options, time ?? TimeProvider.System);

    private AlertSender Sender(AlertStore? store = null) =>
        new(store ?? Store(), contractSearch, new AlertEmails(options, new AlertTokens(options)), mailer, options, NullLogger<AlertSender>.Instance);

    private WebApplicationFactory<Program> Api(params (string Key, string Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Testing")
                .UseSetting("ConnectionStrings:Radar", connectionString)
                .UseSetting("Search:ElasticsearchUrl", search.ElasticsearchUrl.ToString())
                .UseSetting("Search:Alias", alias)
                .UseSetting("RateLimit:AlertsPerHour", "1000")
                .UseSetting("Alerts:SigningKey", SigningKey)
                .UseSetting("Alerts:PublicUrl", "https://radar.test");
            foreach (var (key, value) in settings)
            {
                web.UseSetting(key, value);
            }

            web.ConfigureTestServices(services => services.AddSingleton<IAlertMailer>(mailer));
        });

    private async Task<long> EntityIdAsync(string nif)
    {
        await using var command = dataSource.CreateCommand("SELECT id FROM entities WHERE identifier = @nif");
        command.Parameters.AddWithValue("nif", nif);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static long[] ContractIds(AlertMessage email) =>
        [.. ContractLink().Matches(email.Text).Select(m => long.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))];

    private static JsonObject Computers(long id) => Contract(id);

    private static JsonObject Cleaning(long id, string title, decimal price = 1_200m) => Contract(id, price)
        .With("objectoContrato", title)
        .With("descContrato", "Serviço de limpeza")
        .With("adjudicatarios", new JsonArray(Party(OtherCompanyNif, "Limpezas Exemplo, Lda.")));

    [GeneratedRegex(@"/contratos/(\d+)")]
    private static partial Regex ContractLink();

    [GeneratedRegex(@"/alertas/confirmar#(\S+)")]
    private static partial Regex ConfirmLink();

    private sealed class RecordingMailer : IAlertMailer
    {
        public List<AlertMessage> Sent { get; } = [];

        public bool Fail { get; set; }

        public Task SendAsync(AlertMessage message, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new IOException("SMTP server unavailable");
            }

            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset current = now;

        public override DateTimeOffset GetUtcNow() => current;

        public void Advance(TimeSpan by) => current += by;
    }
}

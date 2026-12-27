using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using Radar.Alerts;
using Radar.Api.Data;
using Radar.Api.Endpoints;
using Radar.Search;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Radar")
    ?? throw new InvalidOperationException("Set ConnectionStrings:Radar (for example ConnectionStrings__Radar).");
builder.Services.AddDbContextPool<RadarDb>(options => options
    .UseNpgsql(connectionString)
    .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking));

var search = builder.Configuration.GetSection("Search").Get<SearchOptions>() ?? new SearchOptions();
builder.Services.AddSingleton(search);
builder.Services.AddHttpClient<ElasticsearchClient>(http =>
{
    http.BaseAddress = search.ElasticsearchUrl;
    http.Timeout = TimeSpan.FromSeconds(10);
});
builder.Services.AddTransient<ContractSearch>();

// Alerts are on when they have a signing key; without one the endpoints are not mapped.
var alerts = builder.Configuration.GetSection("Alerts").Get<AlertOptions>();
if (alerts is { SigningKey.Length: > 0 })
{
    alerts.Validate();
    builder.Services.AddSingleton(alerts);
    builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<AlertTokens>();
    builder.Services.AddSingleton<AlertEmails>();
    builder.Services.AddSingleton<AlertStore>();
    builder.Services.AddSingleton<IAlertMailer, SmtpAlertMailer>();
}

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<SearchUnavailableHandler>();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks()
    .AddCheck<PostgresHealthCheck>("postgres")
    .AddCheck<ElasticsearchHealthCheck>("elasticsearch");

// A public API without accounts: a per-client limit keeps one client from using it all.
var perMinute = builder.Configuration.GetValue("RateLimit:PerMinute", 120);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("api", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1) }));

    // Asking for an alert sends an email, so it has a much lower limit.
    var alertsPerHour = builder.Configuration.GetValue("RateLimit:AlertsPerHour", 10);
    options.AddPolicy("alerts", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = alertsPerHour, Window = TimeSpan.FromHours(1) }));
});

var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy.WithOrigins(origins).AllowAnyHeader().WithMethods("GET")));

// Behind the reverse proxy (deploy/Caddyfile) the visitor's address comes in X-Forwarded-For, set by
// the proxy. Only turned on there: the API is then reachable only through the proxy, so the header
// can't be forged, and the rate limits count visitors instead of the proxy.
var behindProxy = builder.Configuration.GetValue("Proxy:Trusted", false);
if (behindProxy)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    });
}

var app = builder.Build();

if (behindProxy)
{
    app.UseForwardedHeaders();
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseRateLimiter();

app.MapOpenApi();
app.MapHealthChecks("/health");

var api = app.MapGroup("").RequireRateLimiting("api");
api.MapContractEndpoints();
api.MapEntityEndpoints();
api.MapStatusEndpoints();
api.MapSignalEndpoints();
if (alerts is { SigningKey.Length: > 0 })
{
    api.MapAlertEndpoints();
}

app.Run();

/// <summary>Search failures become a 503 with a plain message instead of a 500.</summary>
internal sealed class SearchUnavailableHandler(IProblemDetailsService problems, ILogger<SearchUnavailableHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not (ElasticsearchException or HttpRequestException))
        {
            return false;
        }

        logger.LogError(exception, "Search is unavailable");
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = { Title = "Search is unavailable", Detail = "The search service did not answer. Try again in a moment.", Status = 503 },
        });
    }
}

internal sealed class PostgresHealthCheck(RadarDb db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Cannot connect to PostgreSQL.");
}

internal sealed class ElasticsearchHealthCheck(ElasticsearchClient elastic) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var health = await elastic.SendAsync(HttpMethod.Get, "/_cluster/health", null, cancellationToken);
            return health["status"]?.GetValue<string>() is "green" or "yellow"
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("The Elasticsearch cluster is red.");
        }
        catch (Exception exception) when (exception is ElasticsearchException or HttpRequestException or TaskCanceledException)
        {
            return HealthCheckResult.Unhealthy("Cannot reach Elasticsearch.", exception);
        }
    }
}

public partial class Program;

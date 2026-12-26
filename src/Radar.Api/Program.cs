using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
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
});

var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? [];
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy.WithOrigins(origins).AllowAnyHeader().WithMethods("GET")));

var app = builder.Build();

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

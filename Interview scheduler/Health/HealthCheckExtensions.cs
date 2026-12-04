using System.Net.Mime;
using System.Text.Json;
using InterviewScheduler.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace InterviewScheduler.Health;

/// <summary>
/// /health/live: the process is up and serving requests. No dependencies are checked, so a database outage
/// never gets the instance restarted (restarting would not fix the database).
/// /health/ready: the instance can do useful work, so the database must be reachable and its schema up to date.
/// A failure takes it out of the load balancer until the database is back or the migrations have run.
/// </summary>
public static class HealthCheckExtensions
{
    public const string LivePath = "/health/live";
    public const string ReadyPath = "/health/ready";

    private const string ReadyTag = "ready";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IServiceCollection AddSchedulerHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddDbContextCheck<SchedulerDbContext>("database", HealthStatus.Unhealthy, tags: [ReadyTag])
            .AddCheck<DatabaseSchemaHealthCheck>("database-schema", HealthStatus.Unhealthy, tags: [ReadyTag]);

        // A hung connection attempt must not hang the probe. Kubernetes' default probe timeout is 1s,
        // so set the probe's timeoutSeconds above this.
        services.Configure<HealthCheckServiceOptions>(options =>
        {
            foreach (var registration in options.Registrations.Where(r => r.Tags.Contains(ReadyTag)))
            {
                registration.Timeout = TimeSpan.FromSeconds(5);
            }
        });

        return services;
    }

    public static IEndpointRouteBuilder MapSchedulerHealthChecks(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks(LivePath, new HealthCheckOptions
        {
            Predicate = _ => false,
            ResponseWriter = WriteResponseAsync,
        }).AllowAnonymous();

        endpoints.MapHealthChecks(ReadyPath, new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(ReadyTag),
            ResponseWriter = WriteResponseAsync,
        }).AllowAnonymous();

        return endpoints;
    }

    /// <summary>Check names and statuses only. Exception details stay in the logs, never on an anonymous endpoint.</summary>
    private static Task WriteResponseAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = MediaTypeNames.Application.Json;
        var body = new
        {
            status = report.Status.ToString(),
            totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 1),
            checks = report.Entries.Select(entry => new
            {
                name = entry.Key,
                status = entry.Value.Status.ToString(),
                durationMs = Math.Round(entry.Value.Duration.TotalMilliseconds, 1),
            }),
        };
        return context.Response.WriteAsync(JsonSerializer.Serialize(body, JsonOptions));
    }
}

using InterviewScheduler.Outbox;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace InterviewScheduler.Observability;

public static class TelemetryExtensions
{
    /// <summary>
    /// Traces, metrics and logs, exported over OTLP when the standard OTEL_EXPORTER_OTLP_ENDPOINT setting is present
    /// (OTEL_SERVICE_NAME names the service, so the api and the worker can be told apart). Traces cover incoming
    /// requests, the service's own spans (booking, outbox delivery) and outgoing HTTP calls, whose traceparent header
    /// carries the trace on to the notify service. Every request is sampled, so any booking can be traced afterwards;
    /// if volume becomes a problem, sample in the collector (tail sampling) rather than here.
    /// Without an endpoint the metrics are still visible locally with
    /// "dotnet-counters monitor -n InterviewScheduler --counters InterviewScheduler.Outbox".
    /// </summary>
    public static IServiceCollection AddSchedulerTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        var serviceName = configuration["OTEL_SERVICE_NAME"] is { Length: > 0 } name ? name : "interview-scheduler";

        var openTelemetry = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing => tracing
                .AddSource(SchedulerTelemetry.ActivitySourceName)
                .AddAspNetCoreInstrumentation(options =>
                    options.Filter = http => !http.Request.Path.StartsWithSegments("/health")) // probes are noise
                .AddHttpClientInstrumentation())
            .WithMetrics(metrics => metrics
                .AddMeter(OutboxMetrics.MeterName)
                .AddMeter(InterviewScheduler.Interviews.BookingMetrics.MeterName)
                .AddMeter("Microsoft.AspNetCore.RateLimiting")
                .AddMeter("System.Runtime")
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation())
            .WithLogging(configureBuilder: null, configureOptions: options =>
            {
                options.IncludeScopes = true; // CorrelationId, OutboxMessageId
                options.IncludeFormattedMessage = true;
            });

        if (!string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            openTelemetry.UseOtlpExporter();
        }

        return services;
    }

    public static IApplicationBuilder UseCorrelationId(this IApplicationBuilder app) =>
        app.UseMiddleware<CorrelationIdMiddleware>();
}

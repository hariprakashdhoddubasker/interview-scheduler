using InterviewScheduler.Outbox;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;

namespace InterviewScheduler.Observability;

public static class TelemetryExtensions
{
    /// <summary>
    /// Collects the outbox metrics plus ASP.NET Core, HttpClient and runtime metrics. They are exported over OTLP
    /// when the standard OTEL_EXPORTER_OTLP_ENDPOINT setting is present. Without it they are still visible locally
    /// with "dotnet-counters monitor -n "Interview scheduler" --counters InterviewScheduler.Outbox".
    /// </summary>
    public static IServiceCollection AddSchedulerTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        var openTelemetry = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("interview-scheduler"))
            .WithMetrics(metrics => metrics
                .AddMeter(OutboxMetrics.MeterName)
                .AddMeter(InterviewScheduler.Interviews.BookingMetrics.MeterName)
                .AddMeter("Microsoft.AspNetCore.RateLimiting")
                .AddMeter("System.Runtime")
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation());

        if (!string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            openTelemetry.UseOtlpExporter();
        }

        return services;
    }
}

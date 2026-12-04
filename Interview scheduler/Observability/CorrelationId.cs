using System.Diagnostics;

namespace InterviewScheduler.Observability;

/// <summary>
/// The id that ties together everything one booking caused: its request, the interview row, its outbox messages,
/// every log line and span, and the calls to the notify service.
/// A caller may send its own in X-Correlation-Id (for example a support ticket or a gateway's request id); otherwise
/// it is the request's trace id, so the id found in the database is also what to search the tracing backend for.
/// </summary>
public static class CorrelationId
{
    public const string HeaderName = "X-Correlation-Id";

    public const int MaxLength = 64;

    /// <summary>
    /// Only letters, digits, '-', '_' and '.'. The value goes into logs, headers and the database, so anything that
    /// could forge a log line or a header is refused and replaced rather than passed on.
    /// </summary>
    public static bool IsValid(string? value) =>
        !string.IsNullOrEmpty(value)
        && value.Length <= MaxLength
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    /// <summary>The current trace id, or a new random id when there is no trace.</summary>
    public static string NewFromCurrentTrace() =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity
            ? activity.TraceId.ToHexString()
            : Guid.NewGuid().ToString("N");
}

/// <summary>Scoped: the correlation id of the current request, set by <see cref="CorrelationIdMiddleware"/>.</summary>
public sealed class CorrelationContext
{
    private string? _id;

    public string Id
    {
        get => _id ??= CorrelationId.NewFromCurrentTrace();
        set => _id = CorrelationId.IsValid(value) ? value : throw new ArgumentException("Invalid correlation id.", nameof(value));
    }
}

/// <summary>
/// Picks the request's correlation id, echoes it in the response, tags the request span with it, and puts it in the
/// logging scope so every log line of the request carries it. Runs first, so even error responses carry it.
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context, CorrelationContext correlation)
    {
        var incoming = context.Request.Headers[CorrelationId.HeaderName].ToString();
        correlation.Id = CorrelationId.IsValid(incoming) ? incoming : CorrelationId.NewFromCurrentTrace();

        Activity.Current?.SetTag(SchedulerTelemetry.Tags.CorrelationId, correlation.Id);
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[CorrelationId.HeaderName] = correlation.Id;
            return Task.CompletedTask;
        });

        // A message-template scope: a structured CorrelationId property for JSON and OTLP, readable text in the console.
        using (logger.BeginScope("CorrelationId:{CorrelationId}", correlation.Id))
        {
            await next(context);
        }
    }
}

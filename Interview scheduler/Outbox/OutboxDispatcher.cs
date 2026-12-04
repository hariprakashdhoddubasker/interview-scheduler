using System.Diagnostics;
using System.Text.Json;
using InterviewScheduler.Domain;
using InterviewScheduler.Notifications;
using InterviewScheduler.Observability;
using InterviewScheduler.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace InterviewScheduler.Outbox;

/// <summary>
/// Sends one batch of pending outbox messages. Safe with several instances running: a batch is first
/// claimed with a conditional UPDATE, and each message's lease is renewed just before it is sent, so each
/// message is held by one instance at a time. If an instance dies or overruns a lease, another picks the
/// message up, so delivery is at-least-once; the Idempotency-Key header (the message id) lets the notify
/// service drop the repeat. Overrunning a lease is logged as a warning and counted in
/// <c>outbox.lease.expired</c>.
/// </summary>
/// <remarks>
/// This runs outside any request, across every organisation, so it bypasses the tenant query filter on
/// purpose and changes rows with ExecuteUpdate rather than SaveChanges.
/// </remarks>
public sealed partial class OutboxDispatcher(
    SchedulerDbContext db,
    INotificationSender sender,
    TimeProvider clock,
    OutboxMetrics metrics,
    IOptions<OutboxOptions> options,
    ILogger<OutboxDispatcher> logger)
{
    private const int MaxErrorLength = 2000;

    /// <returns>The number of messages claimed (sent, failed or lost to another instance).</returns>
    public async Task<int> DispatchPendingAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;
        var maxAttempts = settings.MaxAttempts;

        var due = db.OutboxMessages.IgnoreQueryFilters()
            .Where(m => m.ProcessedAtUtc == null && m.AttemptCount < maxAttempts && m.NextAttemptAtUtc <= now);

        var ids = await due
            .OrderBy(m => m.CreatedAtUtc)
            .Select(m => m.Id)
            .Take(settings.BatchSize)
            .ToListAsync(cancellationToken);

        if (ids.Count == 0)
        {
            return 0;
        }

        // Claim: only rows still due are taken, so a row another instance claimed in the meantime is skipped.
        var lockToken = Guid.NewGuid();
        var leaseUntil = now + settings.LeaseDuration;
        await due.Where(m => ids.Contains(m.Id)).ExecuteUpdateAsync(
            s => s.SetProperty(m => m.LockToken, lockToken).SetProperty(m => m.NextAttemptAtUtc, leaseUntil),
            cancellationToken);

        var claimed = await db.OutboxMessages.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.LockToken == lockToken)
            .OrderBy(m => m.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        foreach (var message in claimed)
        {
            await DispatchAsync(message, lockToken, cancellationToken);
        }

        return claimed.Count;
    }

    private async Task DispatchAsync(OutboxMessage message, Guid lockToken, CancellationToken cancellationToken)
    {
        using var activity = StartDeliveryActivity(message);
        using var scope = logger.BeginScope(
            "CorrelationId:{CorrelationId} OutboxMessageId:{OutboxMessageId}", message.CorrelationId, message.Id);

        // The batch lease was taken before the earlier messages in the batch were sent, so give this message a
        // fresh lease. If it is already gone, another instance has the message: sending it here would duplicate it.
        var leaseUntil = clock.GetUtcNow().UtcDateTime + options.Value.LeaseDuration;
        var renewed = await ClaimedBy(message.Id, lockToken).ExecuteUpdateAsync(
            s => s.SetProperty(m => m.NextAttemptAtUtc, leaseUntil), cancellationToken);
        if (renewed == 0)
        {
            activity?.SetTag(SchedulerTelemetry.Tags.OutboxOutcome, "lease_lost_before_send");
            metrics.RecordLeaseExpired(message.Type);
            LogLeaseLostBeforeSend(logger, message.Id, message.Type);
            return;
        }

        try
        {
            await SendAsync(message, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutting down. The lease runs out and the message is picked up again.
            throw;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            activity?.AddException(ex);
            await RecordFailureAsync(message, lockToken, leaseUntil, ex);
            return;
        }

        // Not cancellable: once sent, the message must be marked, or it will be sent again.
        var processedAt = clock.GetUtcNow().UtcDateTime;
        var marked = await ClaimedBy(message.Id, lockToken).ExecuteUpdateAsync(
            s => s.SetProperty(m => m.ProcessedAtUtc, processedAt)
                .SetProperty(m => m.LockToken, (Guid?)null)
                .SetProperty(m => m.LastError, (string?)null),
            CancellationToken.None);

        if (!CheckLeaseAfterSend(message, marked, leaseUntil, processedAt))
        {
            return;
        }

        activity?.SetTag(SchedulerTelemetry.Tags.OutboxOutcome, "delivered");
        metrics.RecordDelivered(message.Type, processedAt - message.CreatedAtUtc);
        LogDelivered(logger, message.Id, message.Type, message.OrgId);
    }

    private Task SendAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var context = new NotificationContext(IdempotencyKey: message.Id.ToString(), message.CorrelationId);
        return message.Type switch
        {
            OutboxMessageTypes.Email => sender.SendEmailAsync(
                Deserialize<EmailNotification>(message), context, cancellationToken),
            OutboxMessageTypes.Sms => sender.SendSmsAsync(
                Deserialize<SmsNotification>(message), context, cancellationToken),
            _ => throw new NotSupportedException($"Unknown outbox message type '{message.Type}'."),
        };
    }

    private async Task RecordFailureAsync(OutboxMessage message, Guid lockToken, DateTime leaseUntil, Exception error)
    {
        var settings = options.Value;
        var failedAt = clock.GetUtcNow().UtcDateTime;
        var attempts = message.AttemptCount + 1;
        var retryAt = failedAt + RetryDelay(attempts, settings);
        var lastError = Truncate($"{error.GetType().Name}: {error.Message}", MaxErrorLength);

        var updated = await ClaimedBy(message.Id, lockToken).ExecuteUpdateAsync(
            s => s.SetProperty(m => m.AttemptCount, attempts)
                .SetProperty(m => m.NextAttemptAtUtc, retryAt)
                .SetProperty(m => m.LockToken, (Guid?)null)
                .SetProperty(m => m.LastError, lastError),
            CancellationToken.None);

        // If another instance took the message over, its attempt is the one that counts.
        if (!CheckLeaseAfterSend(message, updated, leaseUntil, failedAt))
        {
            return;
        }

        Activity.Current?.SetTag(SchedulerTelemetry.Tags.OutboxOutcome, attempts >= settings.MaxAttempts ? "dead_lettered" : "failed");
        if (attempts >= settings.MaxAttempts)
        {
            metrics.RecordDeadLettered(message.Type);
            LogDeadLettered(logger, error, message.Id, message.Type, message.OrgId, attempts);
        }
        else
        {
            LogSendFailed(logger, error, message.Id, message.Type, attempts, retryAt);
        }
    }

    /// <returns>False if another instance took the message over while it was being sent.</returns>
    private bool CheckLeaseAfterSend(OutboxMessage message, int rowsUpdated, DateTime leaseUntil, DateTime finishedAt)
    {
        if (rowsUpdated == 0)
        {
            Activity.Current?.SetTag(SchedulerTelemetry.Tags.OutboxOutcome, "lease_lost_during_send");
            metrics.RecordLeaseExpired(message.Type);
            LogLeaseLostDuringSend(logger, message.Id, message.Type, finishedAt - leaseUntil);
            return false;
        }

        if (finishedAt > leaseUntil)
        {
            metrics.RecordLeaseExpired(message.Type);
            LogLeaseExpiredDuringSend(logger, message.Id, message.Type, finishedAt - leaseUntil);
        }

        return true;
    }

    /// <summary>
    /// One span per delivery attempt, continuing the trace of the booking that wrote the message: its parent is the
    /// booking's span, so a booking and all of its deliveries (retries included) are one trace. The HTTP call to the
    /// notify service becomes a child of this span and carries the trace onward in its traceparent header.
    /// </summary>
    private static Activity? StartDeliveryActivity(OutboxMessage message)
    {
        var name = $"outbox.deliver {message.Type}";
        var activity = ActivityContext.TryParse(message.TraceParent, traceState: null, isRemote: true, out var parent)
            ? SchedulerTelemetry.ActivitySource.StartActivity(name, ActivityKind.Consumer, parent)
            : SchedulerTelemetry.ActivitySource.StartActivity(name, ActivityKind.Consumer);

        activity?.SetTag(SchedulerTelemetry.Tags.CorrelationId, message.CorrelationId);
        activity?.SetTag(SchedulerTelemetry.Tags.OrgId, message.OrgId);
        activity?.SetTag(SchedulerTelemetry.Tags.OutboxMessageId, message.Id);
        activity?.SetTag(SchedulerTelemetry.Tags.OutboxMessageType, message.Type);
        activity?.SetTag(SchedulerTelemetry.Tags.OutboxAttempt, message.AttemptCount + 1);
        return activity;
    }

    private IQueryable<OutboxMessage> ClaimedBy(Guid messageId, Guid lockToken) =>
        db.OutboxMessages.IgnoreQueryFilters().Where(m => m.Id == messageId && m.LockToken == lockToken);

    /// <summary>Exponential backoff with jitter, capped at <see cref="OutboxOptions.MaxRetryDelay"/>.</summary>
    internal static TimeSpan RetryDelay(int attempts, OutboxOptions settings)
    {
        var exponential = settings.InitialRetryDelay.TotalSeconds * Math.Pow(2, Math.Min(attempts - 1, 20));
        var capped = Math.Min(exponential, settings.MaxRetryDelay.TotalSeconds);
        var jitter = 0.8 + (Random.Shared.NextDouble() * 0.4);
        return TimeSpan.FromSeconds(capped * jitter);
    }

    private static T Deserialize<T>(OutboxMessage message) =>
        JsonSerializer.Deserialize<T>(message.PayloadJson, OutboxMessageTypes.SerializerOptions)
        ?? throw new JsonException($"Outbox message {message.Id} has an empty payload.");

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    [LoggerMessage(EventId = 1001, Level = LogLevel.Information,
        Message = "Outbox message {MessageId} ({MessageType}) for organisation {OrgId} delivered")]
    private static partial void LogDelivered(ILogger logger, Guid messageId, string messageType, Guid orgId);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Warning,
        Message = "Outbox message {MessageId} ({MessageType}) failed on attempt {Attempts}; retrying at {RetryAtUtc:O}")]
    private static partial void LogSendFailed(
        ILogger logger, Exception exception, Guid messageId, string messageType, int attempts, DateTime retryAtUtc);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Error,
        Message = "Outbox message {MessageId} ({MessageType}) for organisation {OrgId} dead-lettered after {Attempts} attempts")]
    private static partial void LogDeadLettered(
        ILogger logger, Exception exception, Guid messageId, string messageType, Guid orgId, int attempts);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Warning,
        Message = "Outbox message {MessageId} ({MessageType}) was taken over by another instance before it was sent; skipped. "
            + "The batch took longer than Outbox:LeaseDuration")]
    private static partial void LogLeaseLostBeforeSend(ILogger logger, Guid messageId, string messageType);

    [LoggerMessage(EventId = 1005, Level = LogLevel.Warning,
        Message = "Lease on outbox message {MessageId} ({MessageType}) expired mid-send, {Overrun} past its end, and another "
            + "instance took the message over: it may be delivered twice. Raise Outbox:LeaseDuration above the longest send")]
    private static partial void LogLeaseLostDuringSend(ILogger logger, Guid messageId, string messageType, TimeSpan overrun);

    [LoggerMessage(EventId = 1006, Level = LogLevel.Warning,
        Message = "Lease on outbox message {MessageId} ({MessageType}) expired mid-send, {Overrun} past its end. No other "
            + "instance had taken it over, but one could have. Raise Outbox:LeaseDuration above the longest send")]
    private static partial void LogLeaseExpiredDuringSend(ILogger logger, Guid messageId, string messageType, TimeSpan overrun);
}

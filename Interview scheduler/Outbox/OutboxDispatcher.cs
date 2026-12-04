using System.Text.Json;
using InterviewScheduler.Domain;
using InterviewScheduler.Notifications;
using InterviewScheduler.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace InterviewScheduler.Outbox;

/// <summary>
/// Sends one batch of pending outbox messages. Safe with several instances running: a batch is first
/// claimed with a conditional UPDATE, so each message is held by one instance at a time. If an instance dies
/// holding a batch, the lease runs out and another picks it up, so delivery is at-least-once; the
/// Idempotency-Key header (the message id) lets the notify service drop the repeat.
/// </summary>
/// <remarks>
/// This runs outside any request, across every organisation, so it bypasses the tenant query filter on
/// purpose and changes rows with ExecuteUpdate rather than SaveChanges.
/// </remarks>
public sealed class OutboxDispatcher(
    SchedulerDbContext db,
    INotificationSender sender,
    TimeProvider clock,
    IOptions<OutboxOptions> options,
    ILogger<OutboxDispatcher> logger)
{
    private const int MaxErrorLength = 2000;

    /// <returns>The number of messages claimed (sent or failed).</returns>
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
            await RecordFailureAsync(message, lockToken, ex);
            return;
        }

        // Not cancellable: once sent, the message must be marked, or it will be sent again.
        var processedAt = clock.GetUtcNow().UtcDateTime;
        await ClaimedBy(message.Id, lockToken).ExecuteUpdateAsync(
            s => s.SetProperty(m => m.ProcessedAtUtc, processedAt)
                .SetProperty(m => m.LockToken, (Guid?)null)
                .SetProperty(m => m.LastError, (string?)null),
            CancellationToken.None);

        logger.LogInformation(
            "Outbox message {MessageId} ({MessageType}) for organisation {OrgId} delivered",
            message.Id, message.Type, message.OrgId);
    }

    private Task SendAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var idempotencyKey = message.Id.ToString();
        return message.Type switch
        {
            OutboxMessageTypes.Email => sender.SendEmailAsync(
                Deserialize<EmailNotification>(message), idempotencyKey, cancellationToken),
            OutboxMessageTypes.Sms => sender.SendSmsAsync(
                Deserialize<SmsNotification>(message), idempotencyKey, cancellationToken),
            _ => throw new NotSupportedException($"Unknown outbox message type '{message.Type}'."),
        };
    }

    private async Task RecordFailureAsync(OutboxMessage message, Guid lockToken, Exception error)
    {
        var settings = options.Value;
        var attempts = message.AttemptCount + 1;
        var retryAt = clock.GetUtcNow().UtcDateTime + RetryDelay(attempts, settings);
        var lastError = Truncate($"{error.GetType().Name}: {error.Message}", MaxErrorLength);

        await ClaimedBy(message.Id, lockToken).ExecuteUpdateAsync(
            s => s.SetProperty(m => m.AttemptCount, attempts)
                .SetProperty(m => m.NextAttemptAtUtc, retryAt)
                .SetProperty(m => m.LockToken, (Guid?)null)
                .SetProperty(m => m.LastError, lastError),
            CancellationToken.None);

        if (attempts >= settings.MaxAttempts)
        {
            logger.LogError(error,
                "Outbox message {MessageId} ({MessageType}) for organisation {OrgId} dead-lettered after {Attempts} attempts",
                message.Id, message.Type, message.OrgId, attempts);
        }
        else
        {
            logger.LogWarning(error,
                "Outbox message {MessageId} ({MessageType}) failed on attempt {Attempts}; retrying at {RetryAtUtc:O}",
                message.Id, message.Type, attempts, retryAt);
        }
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
}

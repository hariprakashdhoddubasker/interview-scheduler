namespace InterviewScheduler.Notifications;

/// <param name="IdempotencyKey">Stable across retries (the outbox message id), so the notify service can drop a repeat.</param>
/// <param name="CorrelationId">The booking's correlation id, sent as X-Correlation-Id. Null for messages written before it was recorded.</param>
public sealed record NotificationContext(string IdempotencyKey, string? CorrelationId);

public interface INotificationSender
{
    Task SendEmailAsync(EmailNotification email, NotificationContext context, CancellationToken cancellationToken);

    Task SendSmsAsync(SmsNotification sms, NotificationContext context, CancellationToken cancellationToken);
}

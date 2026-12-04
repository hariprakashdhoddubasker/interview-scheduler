namespace InterviewScheduler.Notifications;

public interface INotificationSender
{
    /// <param name="idempotencyKey">Stable across retries, so the notify service can drop a repeat.</param>
    Task SendEmailAsync(EmailNotification email, string idempotencyKey, CancellationToken cancellationToken);

    /// <param name="idempotencyKey">Stable across retries, so the notify service can drop a repeat.</param>
    Task SendSmsAsync(SmsNotification sms, string idempotencyKey, CancellationToken cancellationToken);
}

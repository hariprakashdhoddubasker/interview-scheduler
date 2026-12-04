using System.Collections.Concurrent;
using InterviewScheduler.Notifications;

namespace InterviewScheduler.Tests;

public sealed class RecordingNotificationSender : INotificationSender
{
    public ConcurrentQueue<(EmailNotification Email, string IdempotencyKey)> Emails { get; } = new();

    public ConcurrentQueue<(SmsNotification Sms, string IdempotencyKey)> Sms { get; } = new();

    /// <summary>When set, every send throws this instead of being recorded.</summary>
    public Exception? FailWith { get; set; }

    public Task SendEmailAsync(EmailNotification email, string idempotencyKey, CancellationToken cancellationToken)
    {
        if (FailWith is not null)
        {
            throw FailWith;
        }

        Emails.Enqueue((email, idempotencyKey));
        return Task.CompletedTask;
    }

    public Task SendSmsAsync(SmsNotification sms, string idempotencyKey, CancellationToken cancellationToken)
    {
        if (FailWith is not null)
        {
            throw FailWith;
        }

        Sms.Enqueue((sms, idempotencyKey));
        return Task.CompletedTask;
    }
}

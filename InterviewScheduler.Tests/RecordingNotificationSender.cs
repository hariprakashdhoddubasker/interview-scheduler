using System.Collections.Concurrent;
using InterviewScheduler.Notifications;

namespace InterviewScheduler.Tests;

public sealed class RecordingNotificationSender : INotificationSender
{
    public ConcurrentQueue<(EmailNotification Email, string IdempotencyKey)> Emails { get; } = new();

    public ConcurrentQueue<(SmsNotification Sms, string IdempotencyKey)> Sms { get; } = new();

    /// <summary>When set, every send throws this instead of being recorded.</summary>
    public Exception? FailWith { get; set; }

    /// <summary>Runs during each send, before it completes: to move the clock or change the database mid-send.</summary>
    public Func<Task>? OnSend { get; set; }

    public int SendCount => Emails.Count + Sms.Count;

    public async Task SendEmailAsync(EmailNotification email, string idempotencyKey, CancellationToken cancellationToken)
    {
        await BeforeCompletingAsync();
        Emails.Enqueue((email, idempotencyKey));
    }

    public async Task SendSmsAsync(SmsNotification sms, string idempotencyKey, CancellationToken cancellationToken)
    {
        await BeforeCompletingAsync();
        Sms.Enqueue((sms, idempotencyKey));
    }

    private async Task BeforeCompletingAsync()
    {
        if (OnSend is not null)
        {
            await OnSend();
        }

        if (FailWith is not null)
        {
            throw FailWith;
        }
    }
}

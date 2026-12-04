using System.Net.Http.Json;
using InterviewScheduler.Observability;

namespace InterviewScheduler.Notifications;

/// <summary>
/// Client for the internal notify service: POST /email and POST /sms, with Idempotency-Key and X-Correlation-Id
/// headers. The traceparent header is added by .NET's HttpClient instrumentation from the current (delivery) span.
/// </summary>
internal sealed class NotifyHttpClient(HttpClient httpClient) : INotificationSender
{
    public Task SendEmailAsync(EmailNotification email, NotificationContext context, CancellationToken cancellationToken) =>
        PostAsync("email", email, context, cancellationToken);

    public Task SendSmsAsync(SmsNotification sms, NotificationContext context, CancellationToken cancellationToken) =>
        PostAsync("sms", sms, context, cancellationToken);

    private async Task PostAsync<T>(string path, T body, NotificationContext context, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("Idempotency-Key", context.IdempotencyKey);
        if (context.CorrelationId is not null)
        {
            request.Headers.Add(CorrelationId.HeaderName, context.CorrelationId);
        }

        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

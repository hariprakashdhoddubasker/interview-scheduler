using System.Net.Http.Json;

namespace InterviewScheduler.Notifications;

/// <summary>Client for the internal notify service: POST /email and POST /sms.</summary>
internal sealed class NotifyHttpClient(HttpClient httpClient) : INotificationSender
{
    public Task SendEmailAsync(EmailNotification email, string idempotencyKey, CancellationToken cancellationToken) =>
        PostAsync("email", email, idempotencyKey, cancellationToken);

    public Task SendSmsAsync(SmsNotification sms, string idempotencyKey, CancellationToken cancellationToken) =>
        PostAsync("sms", sms, idempotencyKey, cancellationToken);

    private async Task PostAsync<T>(string path, T body, string idempotencyKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Add("Idempotency-Key", idempotencyKey);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }
}

using System.Net.Http.Json;
using InterviewScheduler.Interviews;

namespace InterviewScheduler.Tests;

/// <summary>Booking helpers shared by the booking tests.</summary>
public static class BookingTestClient
{
    public static readonly DateTime Tomorrow10Am = ApiFactory.Now.UtcDateTime.Date.AddDays(1).AddHours(10);

    public static string InterviewsUrl(Guid candidateId) => $"/api/candidates/{candidateId}/interviews";

    public static BookInterviewRequest Request(
        Guid interviewerId,
        DateTime scheduledAtUtc,
        int? durationMinutes = null,
        string email = "carl@example.com",
        string phone = "+447700900123") => new()
        {
            InterviewerId = interviewerId,
            ScheduledAt = scheduledAtUtc,
            DurationMinutes = durationMinutes,
            CandidateEmail = email,
            CandidatePhone = phone,
        };

    /// <param name="request">A <see cref="BookInterviewRequest"/>, or any object to send raw JSON.</param>
    public static Task<HttpResponseMessage> BookAsync(
        this HttpClient client, Guid candidateId, object request, string? idempotencyKey = null)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, InterviewsUrl(candidateId))
        {
            Content = JsonContent.Create(request),
        };
        if (idempotencyKey is not null)
        {
            message.Headers.Add(InterviewsController.IdempotencyKeyHeader, idempotencyKey);
        }

        return client.SendAsync(message);
    }

    public static bool IsReplay(this HttpResponseMessage response) =>
        response.Headers.TryGetValues(InterviewsController.IdempotentReplayedHeader, out var values) && values.Contains("true");
}

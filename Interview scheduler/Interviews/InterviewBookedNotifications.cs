using System.Globalization;
using System.Text.Json;
using InterviewScheduler.Domain;
using InterviewScheduler.Notifications;
using InterviewScheduler.Outbox;

namespace InterviewScheduler.Interviews;

/// <summary>Builds the email and SMS that tell a hiring manager an interview was booked.</summary>
internal static class InterviewBookedNotifications
{
    /// <param name="traceParent">The current span's W3C id; delivery continues this trace.</param>
    public static IEnumerable<OutboxMessage> For(
        User hiringManager, Interview interview, Candidate candidate, User interviewer, User bookedBy, DateTime nowUtc,
        string? traceParent)
    {
        var when = interview.ScheduledAtUtc.ToString("dddd d MMMM yyyy 'at' HH:mm 'UTC'", CultureInfo.InvariantCulture);

        var email = new EmailNotification(
            To: hiringManager.Email,
            Subject: $"Interview booked: {candidate.Name}",
            Body: $"""
                Hello {hiringManager.Name},

                {bookedBy.Name} booked a {interview.DurationMinutes}-minute interview with {candidate.Name} on {when}.
                Interviewer: {interviewer.Name}
                Reference: {interview.Id}
                """);
        yield return OutboxMessage.Create(
            interview.OrgId, OutboxMessageTypes.Email, Serialize(email), nowUtc, interview.CorrelationId, traceParent);

        if (!string.IsNullOrWhiteSpace(hiringManager.Phone))
        {
            var sms = new SmsNotification(
                To: hiringManager.Phone,
                Message: $"Interview booked: {candidate.Name} with {interviewer.Name}, {when}, {interview.DurationMinutes} min.");
            yield return OutboxMessage.Create(
                interview.OrgId, OutboxMessageTypes.Sms, Serialize(sms), nowUtc, interview.CorrelationId, traceParent);
        }
    }

    private static string Serialize<T>(T payload) =>
        JsonSerializer.Serialize(payload, OutboxMessageTypes.SerializerOptions);
}

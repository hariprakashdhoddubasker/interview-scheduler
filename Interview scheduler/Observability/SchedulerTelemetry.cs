using System.Diagnostics;

namespace InterviewScheduler.Observability;

/// <summary>The service's own spans. Tags carry ids only, never contact details.</summary>
public static class SchedulerTelemetry
{
    public const string ActivitySourceName = "InterviewScheduler";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);

    public static class Tags
    {
        public const string CorrelationId = "correlation.id";
        public const string OrgId = "org.id";
        public const string InterviewId = "interview.id";
        public const string CandidateId = "candidate.id";
        public const string InterviewerId = "interviewer.id";
        public const string BookingOutcome = "booking.outcome";
        public const string BookingAttempts = "booking.attempts";
        public const string IdempotentReplay = "booking.idempotent_replay";
        public const string OutboxMessageId = "outbox.message.id";
        public const string OutboxMessageType = "outbox.message.type";
        public const string OutboxAttempt = "outbox.attempt";
        public const string OutboxOutcome = "outbox.outcome";
    }
}

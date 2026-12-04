using System.ComponentModel.DataAnnotations;

namespace InterviewScheduler.Interviews;

public sealed record BookInterviewRequest
{
    /// <summary>The user in your organisation who will run the interview.</summary>
    [Required]
    public Guid? InterviewerId { get; init; }

    /// <summary>
    /// Start time in ISO 8601 with "Z" or an explicit offset, for example "2027-01-15T09:30:00Z".
    /// A time without either is refused rather than guessed. Must be in the future.
    /// </summary>
    [Required]
    public DateTime? ScheduledAt { get; init; }

    [Required]
    [EmailAddress]
    [MaxLength(320)]
    public string? CandidateEmail { get; init; }

    /// <summary>E.164 format, for example "+447700900123".</summary>
    [Required]
    [RegularExpression(@"^\+[1-9]\d{6,14}$", ErrorMessage = "Use E.164 format, for example +447700900123.")]
    public string? CandidatePhone { get; init; }
}

public sealed record InterviewResponse(
    Guid Id,
    Guid CandidateId,
    DateTime ScheduledAtUtc,
    InterviewerResponse Interviewer,
    Guid CreatedByUserId,
    DateTime CreatedAtUtc);

public sealed record InterviewerResponse(Guid Id, string Name);

/// <summary>Outcome of a booking. Expected failures are values, not exceptions.</summary>
public abstract record BookingResult
{
    private BookingResult()
    {
    }

    public sealed record Booked(InterviewResponse Interview) : BookingResult;

    public sealed record CandidateNotFound : BookingResult;

    public sealed record Invalid(string Field, string Error) : BookingResult;

    public sealed record InterviewerUnavailable : BookingResult;

    /// <summary>The signed-in user is not a user of the organisation on their token.</summary>
    public sealed record UnknownUser : BookingResult;
}

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace InterviewScheduler.Interviews;

/// <summary>A booking request after normalisation: UTC start, default duration applied, contact details trimmed.</summary>
internal sealed record NewBooking(
    Guid CandidateId,
    Guid InterviewerId,
    DateTime ScheduledAtUtc,
    int DurationMinutes,
    string CandidateEmail,
    string CandidatePhone)
{
    public DateTime EndsAtUtc => ScheduledAtUtc.AddMinutes(DurationMinutes);

    /// <summary>Contact details redacted, so this is safe to log.</summary>
    public override string ToString() =>
        $"{nameof(NewBooking)} {{ CandidateId = {CandidateId}, InterviewerId = {InterviewerId}, "
        + $"ScheduledAtUtc = {ScheduledAtUtc:O}, DurationMinutes = {DurationMinutes}, "
        + $"CandidateEmail = {Redaction.Redacted}, CandidatePhone = {Redaction.Redacted} }}";

    /// <summary>
    /// Fingerprint used to tell a genuine retry from the same Idempotency-Key reused for a different request.
    /// Computed from normalised values, so "+01:00" and the equivalent "Z" time, or an omitted and an explicit
    /// 60-minute duration, count as the same request.
    /// </summary>
    public string ComputeHash()
    {
        var canonical = string.Join('\n',
            CandidateId.ToString("N"),
            InterviewerId.ToString("N"),
            ScheduledAtUtc.ToString("O", CultureInfo.InvariantCulture),
            DurationMinutes.ToString(CultureInfo.InvariantCulture),
            CandidateEmail,
            CandidatePhone);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
}

using System.Text.Json;
using InterviewScheduler.Domain;
using InterviewScheduler.Persistence;
using InterviewScheduler.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace InterviewScheduler.Interviews;

/// <summary>
/// Every query here is limited to the caller's organisation by the DbContext query filters, so a
/// candidate or interviewer of another organisation simply does not exist from this code's point of view.
/// </summary>
public sealed partial class InterviewService(
    SchedulerDbContext db,
    ITenantContextAccessor tenantAccessor,
    TimeProvider clock,
    ILogger<InterviewService> logger)
{
    /// <summary>Tags the overlap query in SQL logs and traces.</summary>
    public const string OverlapCheckTag = "interview-overlap-check";

    /// <summary>How many times a booking is retried when a concurrent booking for the same interviewer wins.</summary>
    internal const int MaxBookingAttempts = 5;

    private static readonly JsonSerializerOptions ResponseJsonOptions = new(JsonSerializerDefaults.Web);

    /// <returns>The candidate's interviews in time order, or null if the candidate is not in the caller's organisation.</returns>
    public async Task<IReadOnlyList<InterviewResponse>?> GetForCandidateAsync(Guid candidateId, CancellationToken cancellationToken)
    {
        if (!await db.Candidates.AnyAsync(c => c.Id == candidateId, cancellationToken))
        {
            return null;
        }

        return await (
                from interview in db.Interviews.AsNoTracking()
                join interviewer in db.Users.AsNoTracking() on interview.InterviewerId equals interviewer.Id
                where interview.CandidateId == candidateId
                orderby interview.ScheduledAtUtc, interview.Id
                select new InterviewResponse(
                    interview.Id,
                    interview.CandidateId,
                    interview.ScheduledAtUtc,
                    interview.DurationMinutes,
                    interview.EndsAtUtc,
                    new InterviewerResponse(interviewer.Id, interviewer.Name),
                    interview.CandidateEmail,
                    interview.CandidatePhone,
                    interview.CreatedByUserId,
                    interview.CreatedAtUtc))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Books the interview, records the candidate's contact details and queues the hiring managers'
    /// notifications, all in one transaction (a single SaveChanges).
    /// </summary>
    /// <remarks>
    /// Concurrency. Two kinds of request can race:
    /// <list type="bullet">
    /// <item>Two bookings for the same interviewer. Each reads the interviewer's <see cref="User.ScheduleVersion"/>,
    /// checks for overlaps, then saves the booking together with an incremented version. The version is a
    /// concurrency token, so the UPDATE only matches if no other booking for that interviewer committed in between.
    /// The loser gets a <see cref="DbUpdateConcurrencyException"/>, its transaction rolls back, and it starts again
    /// from fresh reads: it then sees the winner's interview and either fits around it or gets a 409.</item>
    /// <item>Two requests with the same Idempotency-Key. The key is the primary key of the idempotency record that is
    /// saved with the booking, so only one can commit; the other fails, retries, and replays the stored response.</item>
    /// </list>
    /// </remarks>
    public async Task<BookingResult> BookAsync(
        Guid candidateId, BookInterviewRequest request, string? idempotencyKey, CancellationToken cancellationToken)
    {
        var tenant = tenantAccessor.GetRequired();

        if (idempotencyKey is not null && !IsValidIdempotencyKey(idempotencyKey))
        {
            return new BookingResult.Invalid(
                "Idempotency-Key", $"Must be 1 to {IdempotencyRecord.MaxKeyLength} printable ASCII characters.");
        }

        var scheduledAt = request.ScheduledAt!.Value;
        if (scheduledAt.Kind == DateTimeKind.Unspecified)
        {
            return new BookingResult.Invalid(
                nameof(request.ScheduledAt), "Include a time zone: end with 'Z' for UTC or give an offset such as +01:00.");
        }

        var booking = new NewBooking(
            candidateId,
            request.InterviewerId!.Value,
            scheduledAt.ToUniversalTime(),
            request.DurationMinutes ?? Interview.DefaultDurationMinutes,
            request.CandidateEmail!.Trim(),
            request.CandidatePhone!.Trim());
        var requestHash = idempotencyKey is null ? null : booking.ComputeHash();

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var result = await BookOnceAsync(tenant, booking, idempotencyKey, requestHash, cancellationToken);
                if (idempotencyKey is null || result is BookingResult.Booked or BookingResult.IdempotencyKeyReused)
                {
                    return result;
                }

                // A concurrent request with the same key may have committed after this one looked for it, and its
                // booking may be the reason this one failed (as an overlap, say). The client should get its response.
                return await ReplayAsync(idempotencyKey, requestHash!, cancellationToken) ?? result;
            }
            catch (DbUpdateConcurrencyException) when (attempt >= MaxBookingAttempts)
            {
                db.ChangeTracker.Clear();
                LogScheduleContended(logger, booking.InterviewerId, attempt);
                return new BookingResult.ScheduleContended();
            }
            catch (DbUpdateException ex) when (attempt < MaxBookingAttempts)
            {
                // Another booking for the same interviewer, or with the same Idempotency-Key, committed first.
                // Nothing of this attempt was saved. Start again from fresh reads.
                db.ChangeTracker.Clear();
                LogBookingRetried(logger, ex, booking.InterviewerId, attempt);
            }
        }
    }

    private async Task<BookingResult> BookOnceAsync(
        TenantContext tenant, NewBooking booking, string? idempotencyKey, string? requestHash, CancellationToken cancellationToken)
    {
        // Before any other check: a retry must get the first response even if, say, the time has since passed.
        if (idempotencyKey is not null && await ReplayAsync(idempotencyKey, requestHash!, cancellationToken) is { } replay)
        {
            return replay;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (booking.ScheduledAtUtc <= now)
        {
            return new BookingResult.Invalid(nameof(BookInterviewRequest.ScheduledAt), "The interview must be in the future.");
        }

        var bookedBy = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == tenant.UserId, cancellationToken);
        if (bookedBy is null)
        {
            return new BookingResult.UnknownUser();
        }

        var candidate = await db.Candidates.SingleOrDefaultAsync(c => c.Id == booking.CandidateId, cancellationToken);
        if (candidate is null)
        {
            return new BookingResult.CandidateNotFound();
        }

        // Tracked, and read BEFORE the overlap check: the ScheduleVersion read here is what SaveChanges verifies,
        // so any booking that commits for this interviewer after this point makes our save fail.
        var interviewer = await db.Users.SingleOrDefaultAsync(u => u.Id == booking.InterviewerId, cancellationToken);
        if (interviewer is null)
        {
            return new BookingResult.Invalid(nameof(BookInterviewRequest.InterviewerId), "No such user in your organisation.");
        }

        if (await HasOverlapAsync(booking, cancellationToken))
        {
            return new BookingResult.InterviewerUnavailable();
        }

        candidate.UpdateContactDetails(booking.CandidateEmail, booking.CandidatePhone);
        interviewer.ReserveSchedule();

        var interview = new Interview(
            Guid.NewGuid(), tenant.OrgId, candidate.Id, interviewer.Id, booking.ScheduledAtUtc, booking.DurationMinutes,
            booking.CandidateEmail, booking.CandidatePhone, bookedBy.Id, now);
        db.Interviews.Add(interview);

        var hiringManagers = await db.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.HiringManager)
            .ToListAsync(cancellationToken);

        if (hiringManagers.Count == 0)
        {
            LogNoHiringManager(logger, tenant.OrgId, interview.Id);
        }

        foreach (var hiringManager in hiringManagers)
        {
            db.OutboxMessages.AddRange(
                InterviewBookedNotifications.For(hiringManager, interview, candidate, interviewer, bookedBy, now));
        }

        var response = new InterviewResponse(
            interview.Id,
            interview.CandidateId,
            interview.ScheduledAtUtc,
            interview.DurationMinutes,
            interview.EndsAtUtc,
            new InterviewerResponse(interviewer.Id, interviewer.Name),
            interview.CandidateEmail,
            interview.CandidatePhone,
            interview.CreatedByUserId,
            interview.CreatedAtUtc);

        if (idempotencyKey is not null)
        {
            db.IdempotencyRecords.Add(new IdempotencyRecord(
                tenant.OrgId, idempotencyKey, requestHash!, interview.Id,
                JsonSerializer.Serialize(response, ResponseJsonOptions), bookedBy.Id, now));
        }

        await db.SaveChangesAsync(cancellationToken);

        LogBooked(logger, interview.Id, candidate.Id, tenant.OrgId, bookedBy.Id);
        return new BookingResult.Booked(response, Replayed: false);
    }

    /// <summary>The stored response for this key in the caller's organisation, or null if the key is new.</summary>
    private async Task<BookingResult?> ReplayAsync(string idempotencyKey, string requestHash, CancellationToken cancellationToken)
    {
        var record = await db.IdempotencyRecords.AsNoTracking()
            .SingleOrDefaultAsync(r => r.Key == idempotencyKey, cancellationToken);

        if (record is null)
        {
            return null;
        }

        if (record.RequestHash != requestHash)
        {
            return new BookingResult.IdempotencyKeyReused();
        }

        var response = JsonSerializer.Deserialize<InterviewResponse>(record.ResponseJson, ResponseJsonOptions)
            ?? throw new JsonException($"Idempotency record for interview {record.InterviewId} has an empty response.");
        return new BookingResult.Booked(response, Replayed: true);
    }

    /// <summary>
    /// Whether any of the interviewer's interviews overlaps [start, end). Back-to-back interviews do not overlap.
    /// The lower bound on ScheduledAtUtc only narrows the index range: no interview is longer than
    /// <see cref="Interview.MaxDuration"/>, so one starting earlier cannot reach this booking.
    /// </summary>
    private Task<bool> HasOverlapAsync(NewBooking booking, CancellationToken cancellationToken)
    {
        var start = booking.ScheduledAtUtc;
        var end = booking.EndsAtUtc;
        var earliestOverlappingStart = start - Interview.MaxDuration;

        return db.Interviews
            .TagWith(OverlapCheckTag)
            .AnyAsync(i => i.InterviewerId == booking.InterviewerId
                    && i.ScheduledAtUtc > earliestOverlappingStart
                    && i.ScheduledAtUtc < end
                    && i.EndsAtUtc > start,
                cancellationToken);
    }

    private static bool IsValidIdempotencyKey(string key) =>
        key.Length is > 0 and <= IdempotencyRecord.MaxKeyLength && key.All(c => c is >= '!' and <= '~');

    [LoggerMessage(EventId = 2001, Level = LogLevel.Information,
        Message = "Interview {InterviewId} booked for candidate {CandidateId} in organisation {OrgId} by user {UserId}")]
    private static partial void LogBooked(ILogger logger, Guid interviewId, Guid candidateId, Guid orgId, Guid userId);

    [LoggerMessage(EventId = 2002, Level = LogLevel.Warning,
        Message = "Organisation {OrgId} has no hiring manager; nobody will be notified of interview {InterviewId}")]
    private static partial void LogNoHiringManager(ILogger logger, Guid orgId, Guid interviewId);

    [LoggerMessage(EventId = 2003, Level = LogLevel.Information,
        Message = "Booking for interviewer {InterviewerId} lost a race with a concurrent booking on attempt {Attempt}; retrying")]
    private static partial void LogBookingRetried(ILogger logger, Exception exception, Guid interviewerId, int attempt);

    [LoggerMessage(EventId = 2004, Level = LogLevel.Warning,
        Message = "Booking for interviewer {InterviewerId} gave up after {Attempts} attempts under concurrent bookings")]
    private static partial void LogScheduleContended(ILogger logger, Guid interviewerId, int attempts);
}

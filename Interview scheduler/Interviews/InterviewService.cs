using InterviewScheduler.Domain;
using InterviewScheduler.Persistence;
using InterviewScheduler.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace InterviewScheduler.Interviews;

/// <summary>
/// Every query here is limited to the caller's organisation by the DbContext query filters, so a
/// candidate or interviewer of another organisation simply does not exist from this code's point of view.
/// </summary>
public sealed class InterviewService(
    SchedulerDbContext db,
    ITenantContextAccessor tenantAccessor,
    TimeProvider clock,
    ILogger<InterviewService> logger)
{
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
                    new InterviewerResponse(interviewer.Id, interviewer.Name),
                    interview.CreatedByUserId,
                    interview.CreatedAtUtc))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Books the interview, records the candidate's contact details and queues the hiring managers'
    /// notifications, all in one transaction (a single SaveChanges).
    /// </summary>
    public async Task<BookingResult> BookAsync(Guid candidateId, BookInterviewRequest request, CancellationToken cancellationToken)
    {
        var tenant = tenantAccessor.GetRequired();
        var now = clock.GetUtcNow().UtcDateTime;

        var scheduledAt = request.ScheduledAt!.Value;
        if (scheduledAt.Kind == DateTimeKind.Unspecified)
        {
            return new BookingResult.Invalid(
                nameof(request.ScheduledAt), "Include a time zone: end with 'Z' for UTC or give an offset such as +01:00.");
        }

        var scheduledAtUtc = scheduledAt.ToUniversalTime();
        if (scheduledAtUtc <= now)
        {
            return new BookingResult.Invalid(nameof(request.ScheduledAt), "The interview must be in the future.");
        }

        var bookedBy = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == tenant.UserId, cancellationToken);
        if (bookedBy is null)
        {
            return new BookingResult.UnknownUser();
        }

        var candidate = await db.Candidates.SingleOrDefaultAsync(c => c.Id == candidateId, cancellationToken);
        if (candidate is null)
        {
            return new BookingResult.CandidateNotFound();
        }

        var interviewerId = request.InterviewerId!.Value;
        var interviewer = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == interviewerId, cancellationToken);
        if (interviewer is null)
        {
            return new BookingResult.Invalid(nameof(request.InterviewerId), "No such user in your organisation.");
        }

        if (await IsInterviewerBookedAsync(interviewerId, scheduledAtUtc, cancellationToken))
        {
            return new BookingResult.InterviewerUnavailable();
        }

        candidate.UpdateContactDetails(request.CandidateEmail!, request.CandidatePhone!);

        var interview = new Interview(
            Guid.NewGuid(), tenant.OrgId, candidate.Id, interviewer.Id, scheduledAtUtc, bookedBy.Id, now);
        db.Interviews.Add(interview);

        var hiringManagers = await db.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.HiringManager)
            .ToListAsync(cancellationToken);

        if (hiringManagers.Count == 0)
        {
            logger.LogWarning(
                "Organisation {OrgId} has no hiring manager; nobody will be notified of interview {InterviewId}",
                tenant.OrgId, interview.Id);
        }

        foreach (var hiringManager in hiringManagers)
        {
            db.OutboxMessages.AddRange(
                InterviewBookedNotifications.For(hiringManager, interview, candidate, interviewer, bookedBy, now));
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Lost a race with a concurrent booking of the same slot: the unique index stopped the duplicate.
            // Checking the slot again tells that apart from any other database failure.
            if (await IsInterviewerBookedAsync(interviewerId, scheduledAtUtc, CancellationToken.None))
            {
                return new BookingResult.InterviewerUnavailable();
            }

            throw;
        }

        logger.LogInformation(
            "Interview {InterviewId} booked for candidate {CandidateId} in organisation {OrgId} by user {UserId}",
            interview.Id, candidate.Id, tenant.OrgId, bookedBy.Id);

        return new BookingResult.Booked(new InterviewResponse(
            interview.Id,
            interview.CandidateId,
            interview.ScheduledAtUtc,
            new InterviewerResponse(interviewer.Id, interviewer.Name),
            interview.CreatedByUserId,
            interview.CreatedAtUtc));
    }

    private Task<bool> IsInterviewerBookedAsync(Guid interviewerId, DateTime scheduledAtUtc, CancellationToken cancellationToken) =>
        db.Interviews.AnyAsync(i => i.InterviewerId == interviewerId && i.ScheduledAtUtc == scheduledAtUtc, cancellationToken);
}

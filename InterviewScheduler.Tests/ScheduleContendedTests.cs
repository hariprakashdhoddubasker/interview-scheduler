using System.Net;
using InterviewScheduler.Interviews;
using Microsoft.EntityFrameworkCore;
using static InterviewScheduler.Tests.BookingTestClient;

namespace InterviewScheduler.Tests;

public sealed class ScheduleContendedTests
{
    public static TheoryData<TestDatabase> Databases => TestDatabases.Available;

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task Losing_every_attempt_to_concurrent_bookings_is_503_with_Retry_After_and_saves_nothing(TestDatabase database)
    {
        var thief = new ScheduleThief();
        using var factory = new ApiFactory { Database = database, Interceptors = [thief] };
        var org = await factory.CreateOrgAsync();
        thief.Steal = () => factory.InOrgAsync(org.OrgId, db => db.Users
            .Where(u => u.Id == org.InterviewerId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.ScheduleVersion, u => u.ScheduleVersion + 1)));

        var response = await factory.CreateClientFor(org.OrgId, org.RecruiterId)
            .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am), idempotencyKey: "contended-1");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(1), response.Headers.RetryAfter?.Delta);
        Assert.Contains("Retry-After", await response.Content.ReadAsStringAsync());
        Assert.Equal(5, thief.Thefts); // InterviewService.MaxBookingAttempts
        Assert.Single(factory.Logs.WithEventId(2004));

        var (interviews, outbox, idempotency) = await factory.InOrgAsync(org.OrgId, async db =>
            (await db.Interviews.CountAsync(), await db.OutboxMessages.CountAsync(), await db.IdempotencyRecords.CountAsync()));
        Assert.Equal((0, 0, 0), (interviews, outbox, idempotency));

        // Retrying the same request, as Retry-After invites, books it once the contention has passed.
        thief.Steal = null;
        var retry = await factory.CreateClientFor(org.OrgId, org.RecruiterId)
            .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am), idempotencyKey: "contended-1");
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.False(retry.IsReplay());
    }
}

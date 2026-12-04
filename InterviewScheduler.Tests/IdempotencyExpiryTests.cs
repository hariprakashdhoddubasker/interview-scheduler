using System.Net;
using InterviewScheduler.Idempotency;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static InterviewScheduler.Tests.BookingTestClient;

namespace InterviewScheduler.Tests;

/// <summary>These move the clock, so each gets its own app.</summary>
public sealed class IdempotencyExpiryTests : IDisposable
{
    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Retry_after_the_interview_time_has_passed_still_gets_the_first_response()
    {
        var org = await _factory.CreateOrgAsync();
        var client = _factory.CreateClientFor(org.OrgId, org.RecruiterId);
        var request = Request(org.InterviewerId, ApiFactory.Now.UtcDateTime.AddHours(1));
        Assert.Equal(HttpStatusCode.Created, (await client.BookAsync(org.CandidateId, request, "booking-1")).StatusCode);

        _factory.Clock.Advance(TimeSpan.FromHours(3)); // a "past" time would now fail validation

        var retry = await client.BookAsync(org.CandidateId, request, "booking-1");
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.True(retry.IsReplay());
    }

    [Fact]
    public async Task Records_older_than_24_hours_are_deleted_and_a_late_retry_is_still_stopped_by_the_overlap_check()
    {
        var org = await _factory.CreateOrgAsync();
        var client = _factory.CreateClientFor(org.OrgId, org.RecruiterId);
        var request = Request(org.InterviewerId, Tomorrow10Am.AddDays(5));
        await client.BookAsync(org.CandidateId, request, "booking-1");

        _factory.Clock.Advance(TimeSpan.FromHours(23));
        Assert.Equal(0, await CleanAsync());

        _factory.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, await CleanAsync());
        Assert.Single(_factory.Logs.WithEventId(2101));

        var lateRetry = await client.BookAsync(org.CandidateId, request, "booking-1");
        Assert.Equal(HttpStatusCode.Conflict, lateRetry.StatusCode); // it overlaps the booking it repeats
        Assert.Equal(1, await _factory.InOrgAsync(org.OrgId, db => db.Interviews.CountAsync()));
    }

    private async Task<int> CleanAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IdempotencyCleaner>().DeleteExpiredAsync(CancellationToken.None);
    }
}

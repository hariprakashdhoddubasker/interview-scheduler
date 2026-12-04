using System.Net;
using System.Net.Http.Json;
using InterviewScheduler.Interviews;
using Microsoft.EntityFrameworkCore;
using static InterviewScheduler.Tests.BookingTestClient;

namespace InterviewScheduler.Tests;

/// <summary>
/// Concurrent bookings through the real HTTP pipeline and database. Every test runs on SQLite and, when configured,
/// on SQL Server (see <see cref="TestDatabases"/>), where writers really do run in parallel.
/// </summary>
public sealed class BookingConcurrencyTests
{
    public static TheoryData<TestDatabase> Databases => TestDatabases.Available;

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task Two_overlapping_bookings_racing_for_one_interviewer_only_one_is_saved(TestDatabase database)
    {
        var barrier = new OverlapCheckBarrier(participants: 2);
        using var factory = new ApiFactory { Database = database, Interceptors = [barrier] };
        var org = await factory.CreateOrgAsync();

        var responses = await Task.WhenAll(
            factory.CreateClientFor(org.OrgId, org.RecruiterId)
                .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am, 60)), // 10:00-11:00
            factory.CreateClientFor(org.OrgId, org.RecruiterId)
                .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddMinutes(30), 60))); // 10:30-11:30

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());

        // Both requests checked for overlaps before either saved, so both saw a free slot. The schedule version
        // stopped the second save; its retry (the third overlap check) then found the first booking.
        Assert.Equal(3, barrier.Arrivals);
        Assert.Single(factory.Logs.WithEventId(2003));

        var (interviews, outbox) = await factory.InOrgAsync(org.OrgId, async db =>
            (await db.Interviews.CountAsync(), await db.OutboxMessages.CountAsync()));
        Assert.Equal(1, interviews);
        Assert.Equal(2, outbox); // the losing booking left nothing behind
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task Two_overlapping_bookings_racing_for_one_candidate_with_different_interviewers_only_one_is_saved(
        TestDatabase database)
    {
        var barrier = new OverlapCheckBarrier(participants: 2);
        using var factory = new ApiFactory { Database = database, Interceptors = [barrier] };
        var org = await factory.CreateOrgAsync();

        // Different interviewers, so only the candidate's schedule version can stop the second save.
        var responses = await Task.WhenAll(
            factory.CreateClientFor(org.OrgId, org.RecruiterId)
                .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am, 60)),
            factory.CreateClientFor(org.OrgId, org.RecruiterId)
                .BookAsync(org.CandidateId, Request(org.HiringManagerIds[0], Tomorrow10Am.AddMinutes(30), 60)));

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        var conflict = responses.Single(r => r.StatusCode == HttpStatusCode.Conflict);
        Assert.Contains("candidate", (await conflict.Content.ReadFromJsonAsync<Microsoft.AspNetCore.Mvc.ProblemDetails>())!.Title);
        Assert.Equal(3, barrier.Arrivals);
        Assert.Single(factory.Logs.WithEventId(2003));
        Assert.Equal(1, await factory.InOrgAsync(org.OrgId, db => db.Interviews.CountAsync()));
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task Two_bookings_racing_for_free_slots_of_one_interviewer_are_both_saved(TestDatabase database)
    {
        var barrier = new OverlapCheckBarrier(participants: 2);
        using var factory = new ApiFactory { Database = database, Interceptors = [barrier] };
        var org = await factory.CreateOrgAsync();

        var responses = await Task.WhenAll(
            factory.CreateClientFor(org.OrgId, org.RecruiterId)
                .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am, 60)),
            factory.CreateClientFor(org.OrgId, org.RecruiterId)
                .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddHours(1), 60)));

        // The loser of the race is retried, not refused: the retry finds the slot still free.
        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(3, barrier.Arrivals);
        Assert.Equal(2, await factory.InOrgAsync(org.OrgId, db => db.Interviews.CountAsync()));
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task Two_requests_racing_with_the_same_idempotency_key_make_one_booking_and_get_the_same_response(
        TestDatabase database)
    {
        var barrier = new OverlapCheckBarrier(participants: 2);
        using var factory = new ApiFactory { Database = database, Interceptors = [barrier] };
        var org = await factory.CreateOrgAsync();
        var request = Request(org.InterviewerId, Tomorrow10Am);

        var responses = await Task.WhenAll(
            factory.CreateClientFor(org.OrgId, org.RecruiterId).BookAsync(org.CandidateId, request, "retry-me"),
            factory.CreateClientFor(org.OrgId, org.RecruiterId).BookAsync(org.CandidateId, request, "retry-me"));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Single(responses, r => r.IsReplay());
        var bodies = await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()));
        Assert.Equal(bodies[0], bodies[1]);

        var (interviews, outbox, records) = await factory.InOrgAsync(org.OrgId, async db => (
            await db.Interviews.CountAsync(), await db.OutboxMessages.CountAsync(), await db.IdempotencyRecords.CountAsync()));
        Assert.Equal(1, interviews);
        Assert.Equal(2, outbox);
        Assert.Equal(1, records);
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task Many_overlapping_bookings_at_once_save_exactly_one(TestDatabase database)
    {
        using var factory = new ApiFactory { Database = database };
        var org = await factory.CreateOrgAsync();

        // Ten clients go for slots a minute apart: every pair overlaps. No barrier; real scheduling decides.
        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            factory.CreateClientFor(org.OrgId, org.RecruiterId)
                .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddMinutes(i), 60))));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(9, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, await factory.InOrgAsync(org.OrgId, db => db.Interviews.CountAsync()));
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task Many_bookings_at_once_for_free_slots_all_succeed(TestDatabase database)
    {
        using var factory = new ApiFactory { Database = database };
        var org = await factory.CreateOrgAsync();

        // Each failed save means another booking committed, so with 5 requests none can lose more than 4 times:
        // all must get through within the 5 attempts allowed.
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(i =>
            factory.CreateClientFor(org.OrgId, org.RecruiterId)
                .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddHours(i), 60))));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        var listed = await factory.CreateClientFor(org.OrgId, org.RecruiterId)
            .GetFromJsonAsync<List<InterviewResponse>>(InterviewsUrl(org.CandidateId));
        Assert.Equal(Enumerable.Range(0, 5).Select(i => Tomorrow10Am.AddHours(i)), listed!.Select(i => i.ScheduledAtUtc));
    }

    [Theory]
    [MemberData(nameof(Databases))]
    public async Task Idempotency_keys_are_case_sensitive(TestDatabase database)
    {
        using var factory = new ApiFactory { Database = database };
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        var upper = await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am), "Key-A");
        var lower = await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddHours(2)), "key-a");

        Assert.Equal(HttpStatusCode.Created, upper.StatusCode);
        Assert.Equal(HttpStatusCode.Created, lower.StatusCode);
        Assert.False(lower.IsReplay());
    }
}

using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static InterviewScheduler.Tests.BookingTestClient;

namespace InterviewScheduler.Tests;

public sealed class RateLimitingTests : IDisposable
{
    // Three bookings per organisation, and no refill within the test.
    private readonly ApiFactory _factory = new()
    {
        Configure = builder =>
        {
            builder.UseSetting("RateLimiting:Booking:TokenLimit", "3");
            builder.UseSetting("RateLimiting:Booking:TokensPerPeriod", "1");
            builder.UseSetting("RateLimiting:Booking:ReplenishmentPeriod", "01:00:00");
        },
    };

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Bookings_over_the_organisations_limit_get_429_with_retry_after_and_are_not_saved()
    {
        var org = await _factory.CreateOrgAsync();
        var client = _factory.CreateClientFor(org.OrgId, org.RecruiterId);

        var responses = new List<HttpResponseMessage>();
        for (var i = 0; i < 4; i++)
        {
            responses.Add(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddHours(i))));
        }

        Assert.All(responses.Take(3), r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        var limited = responses[3];
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        var problem = await limited.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(429, problem!.Status);
        Assert.Equal(3, await _factory.InOrgAsync(org.OrgId, db => db.Interviews.CountAsync()));
        Assert.Contains(org.OrgId.ToString(), Assert.Single(_factory.Logs.WithEventId(3001)).Message);
    }

    [Fact]
    public async Task One_organisation_reaching_its_limit_does_not_affect_another()
    {
        var busy = await _factory.CreateOrgAsync();
        var other = await _factory.CreateOrgAsync();
        var busyClient = _factory.CreateClientFor(busy.OrgId, busy.RecruiterId);
        for (var i = 0; i < 4; i++)
        {
            await busyClient.BookAsync(busy.CandidateId, Request(busy.InterviewerId, Tomorrow10Am.AddHours(i)));
        }

        // Another user of the same organisation shares its limit...
        var sameOrg = await _factory.CreateClientFor(busy.OrgId, busy.HiringManagerIds[0])
            .BookAsync(busy.SecondCandidateId, Request(busy.InterviewerId, Tomorrow10Am.AddDays(1)));
        Assert.Equal(HttpStatusCode.TooManyRequests, sameOrg.StatusCode);

        // ...but another organisation has its own.
        var otherOrg = await _factory.CreateClientFor(other.OrgId, other.RecruiterId)
            .BookAsync(other.CandidateId, Request(other.InterviewerId, Tomorrow10Am));
        Assert.Equal(HttpStatusCode.Created, otherOrg.StatusCode);
    }

    [Fact]
    public async Task Reading_interviews_is_not_limited()
    {
        var org = await _factory.CreateOrgAsync();
        var client = _factory.CreateClientFor(org.OrgId, org.RecruiterId);
        for (var i = 0; i < 4; i++)
        {
            await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddHours(i)));
        }

        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(InterviewsUrl(org.CandidateId))).StatusCode);
        }
    }
}

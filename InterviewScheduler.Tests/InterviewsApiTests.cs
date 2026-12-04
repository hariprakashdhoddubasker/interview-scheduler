using System.Net;
using System.Net.Http.Json;
using InterviewScheduler.Interviews;
using InterviewScheduler.Outbox;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InterviewScheduler.Tests;

public sealed class InterviewsApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static readonly DateTime InFuture = ApiFactory.Now.UtcDateTime.AddDays(7);

    [Fact]
    public async Task Booking_creates_interview_and_lists_it_with_its_interviewer()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        var post = await client.PostAsJsonAsync(InterviewsUrl(org.CandidateId), Request(org.InterviewerId, InFuture));

        Assert.Equal(HttpStatusCode.Created, post.StatusCode);
        var booked = await post.Content.ReadFromJsonAsync<InterviewResponse>();
        Assert.NotNull(booked);
        Assert.Equal(InFuture, booked.ScheduledAtUtc);
        Assert.Equal(org.RecruiterId, booked.CreatedByUserId);

        var listed = await client.GetFromJsonAsync<List<InterviewResponse>>(InterviewsUrl(org.CandidateId));
        var interview = Assert.Single(listed!);
        Assert.Equal(booked.Id, interview.Id);
        Assert.Equal(new InterviewerResponse(org.InterviewerId, "Ivan Interviewer"), interview.Interviewer);
        Assert.Equal(DateTimeKind.Utc, interview.ScheduledAtUtc.Kind);
    }

    [Fact]
    public async Task Listing_is_in_time_order()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        await client.PostAsJsonAsync(InterviewsUrl(org.CandidateId), Request(org.InterviewerId, InFuture.AddDays(2)));
        await client.PostAsJsonAsync(InterviewsUrl(org.CandidateId), Request(org.InterviewerId, InFuture));

        var listed = await client.GetFromJsonAsync<List<InterviewResponse>>(InterviewsUrl(org.CandidateId));

        Assert.Equal([InFuture, InFuture.AddDays(2)], listed!.Select(i => i.ScheduledAtUtc));
    }

    [Fact]
    public async Task Booking_records_candidate_contact_details_and_queues_email_and_sms_per_hiring_manager()
    {
        var org = await factory.CreateOrgAsync(hiringManagers: 2);
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        var post = await client.PostAsJsonAsync(InterviewsUrl(org.CandidateId), Request(org.InterviewerId, InFuture));
        Assert.Equal(HttpStatusCode.Created, post.StatusCode);

        var (candidate, outbox) = await factory.InOrgAsync(org.OrgId, async db => (
            await db.Candidates.SingleAsync(c => c.Id == org.CandidateId),
            await db.OutboxMessages.ToListAsync()));

        Assert.Equal("carl@example.com", candidate.Email);
        Assert.Equal("+447700900123", candidate.Phone);
        Assert.Equal(2, outbox.Count(m => m.Type == OutboxMessageTypes.Email));
        Assert.Equal(2, outbox.Count(m => m.Type == OutboxMessageTypes.Sms));
        Assert.All(outbox, m => Assert.Null(m.ProcessedAtUtc));
        Assert.Contains(outbox, m => m.PayloadJson.Contains("hana0@example.com"));
        Assert.Contains(outbox, m => m.PayloadJson.Contains("hana1@example.com"));
    }

    [Fact]
    public async Task Another_organisation_cannot_see_or_book_a_candidate()
    {
        var acme = await factory.CreateOrgAsync();
        var globex = await factory.CreateOrgAsync();
        var acmeClient = factory.CreateClientFor(acme.OrgId, acme.RecruiterId);
        await acmeClient.PostAsJsonAsync(InterviewsUrl(acme.CandidateId), Request(acme.InterviewerId, InFuture));
        var globexClient = factory.CreateClientFor(globex.OrgId, globex.RecruiterId);

        var get = await globexClient.GetAsync(InterviewsUrl(acme.CandidateId));
        var post = await globexClient.PostAsJsonAsync(
            InterviewsUrl(acme.CandidateId), Request(globex.InterviewerId, InFuture.AddHours(1)));

        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, post.StatusCode);
        var acmeInterviews = await factory.InOrgAsync(acme.OrgId, db => db.Interviews.CountAsync());
        Assert.Equal(1, acmeInterviews);
    }

    [Fact]
    public async Task Interviewer_from_another_organisation_is_rejected()
    {
        var acme = await factory.CreateOrgAsync();
        var globex = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(acme.OrgId, acme.RecruiterId);

        var post = await client.PostAsJsonAsync(InterviewsUrl(acme.CandidateId), Request(globex.InterviewerId, InFuture));

        await AssertValidationErrorAsync(post, nameof(BookInterviewRequest.InterviewerId));
    }

    [Fact]
    public async Task Signed_in_user_must_belong_to_the_organisation_on_their_token()
    {
        var acme = await factory.CreateOrgAsync();
        var globex = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(acme.OrgId, globex.RecruiterId);

        var post = await client.PostAsJsonAsync(InterviewsUrl(acme.CandidateId), Request(acme.InterviewerId, InFuture));

        Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
    }

    [Fact]
    public async Task Time_in_the_past_is_rejected()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        var post = await client.PostAsJsonAsync(
            InterviewsUrl(org.CandidateId), Request(org.InterviewerId, ApiFactory.Now.UtcDateTime.AddMinutes(-1)));

        await AssertValidationErrorAsync(post, nameof(BookInterviewRequest.ScheduledAt));
    }

    [Fact]
    public async Task Time_without_a_zone_is_rejected_and_an_offset_is_converted_to_utc()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        var noZone = await client.PostAsJsonAsync(InterviewsUrl(org.CandidateId), RawRequest(org.InterviewerId, "2027-01-15T09:30:00"));
        var withOffset = await client.PostAsJsonAsync(InterviewsUrl(org.CandidateId), RawRequest(org.InterviewerId, "2027-01-15T09:30:00+05:30"));

        await AssertValidationErrorAsync(noZone, nameof(BookInterviewRequest.ScheduledAt));
        Assert.Equal(HttpStatusCode.Created, withOffset.StatusCode);
        var booked = await withOffset.Content.ReadFromJsonAsync<InterviewResponse>();
        Assert.Equal(new DateTime(2027, 1, 15, 4, 0, 0, DateTimeKind.Utc), booked!.ScheduledAtUtc);
    }

    [Theory]
    [InlineData("not-an-email", "+447700900123", nameof(BookInterviewRequest.CandidateEmail))]
    [InlineData("carl@example.com", "07700 900123", nameof(BookInterviewRequest.CandidatePhone))]
    [InlineData(null, "+447700900123", nameof(BookInterviewRequest.CandidateEmail))]
    public async Task Invalid_contact_details_are_rejected(string? email, string phone, string field)
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        var post = await client.PostAsJsonAsync(InterviewsUrl(org.CandidateId),
            Request(org.InterviewerId, InFuture) with { CandidateEmail = email, CandidatePhone = phone });

        await AssertValidationErrorAsync(post, field);
        Assert.Equal(0, await factory.InOrgAsync(org.OrgId, db => db.OutboxMessages.CountAsync()));
    }

    [Fact]
    public async Task Interviewer_cannot_be_double_booked()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        await client.PostAsJsonAsync(InterviewsUrl(org.CandidateId), Request(org.InterviewerId, InFuture));

        var second = await client.PostAsJsonAsync(InterviewsUrl(org.CandidateId), Request(org.InterviewerId, InFuture));

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Requests_without_a_signed_in_user_are_rejected()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClient();

        var get = await client.GetAsync(InterviewsUrl(org.CandidateId));

        Assert.Equal(HttpStatusCode.Unauthorized, get.StatusCode);
    }

    private static string InterviewsUrl(Guid candidateId) => $"/api/candidates/{candidateId}/interviews";

    private static BookInterviewRequest Request(Guid interviewerId, DateTime scheduledAtUtc) => new()
    {
        InterviewerId = interviewerId,
        ScheduledAt = scheduledAtUtc,
        CandidateEmail = "carl@example.com",
        CandidatePhone = "+447700900123",
    };

    private static object RawRequest(Guid interviewerId, string scheduledAt) => new
    {
        interviewerId,
        scheduledAt,
        candidateEmail = "carl@example.com",
        candidatePhone = "+447700900123",
    };

    private static async Task AssertValidationErrorAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains(problem!.Errors.Keys, key => key.Equals(field, StringComparison.OrdinalIgnoreCase));
    }
}

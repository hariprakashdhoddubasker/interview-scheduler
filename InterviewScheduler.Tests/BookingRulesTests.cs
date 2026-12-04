using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using InterviewScheduler.Auth;
using InterviewScheduler.Interviews;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static InterviewScheduler.Tests.BookingTestClient;

namespace InterviewScheduler.Tests;

public sealed class BookingRulesTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    // ---- Duration ----

    [Fact]
    public async Task Duration_defaults_to_60_minutes()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        var booked = await ReadAsync(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am)));

        Assert.Equal(60, booked.DurationMinutes);
        Assert.Equal(Tomorrow10Am.AddHours(1), booked.EndsAtUtc);
    }

    [Fact]
    public async Task Client_can_set_the_duration_and_it_is_listed()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        await ReadAsync(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am, durationMinutes: 45)));

        var listed = Assert.Single((await client.GetFromJsonAsync<List<InterviewResponse>>(InterviewsUrl(org.CandidateId)))!);
        Assert.Equal(45, listed.DurationMinutes);
        Assert.Equal(Tomorrow10Am.AddMinutes(45), listed.EndsAtUtc);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(481)]
    [InlineData(-60)]
    public async Task Duration_out_of_range_is_rejected(int durationMinutes)
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        var response = await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am, durationMinutes));

        await AssertValidationErrorAsync(response, nameof(BookInterviewRequest.DurationMinutes));
    }

    // ---- Overlap ----

    /// <summary>The interviewer already has 10:00 to 11:00.</summary>
    [Theory]
    [InlineData(30, 60, HttpStatusCode.Conflict)] // 10:30-11:30, overlaps the end
    [InlineData(-30, 60, HttpStatusCode.Conflict)] // 09:30-10:30, overlaps the start
    [InlineData(15, 15, HttpStatusCode.Conflict)] // 10:15-10:30, inside
    [InlineData(-60, 180, HttpStatusCode.Conflict)] // 09:00-12:00, contains it
    [InlineData(0, 60, HttpStatusCode.Conflict)] // same slot
    [InlineData(-60, 60, HttpStatusCode.Created)] // 09:00-10:00, ends as it starts
    [InlineData(60, 30, HttpStatusCode.Created)] // 11:00-11:30, starts as it ends
    [InlineData(-480, 480, HttpStatusCode.Created)] // 02:00-10:00, the longest allowed, ends as it starts
    public async Task Booking_that_overlaps_the_interviewers_existing_interview_is_rejected(
        int startOffsetMinutes, int durationMinutes, HttpStatusCode expected)
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        await ReadAsync(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am, 60)));

        var response = await client.BookAsync(org.CandidateId,
            Request(org.InterviewerId, Tomorrow10Am.AddMinutes(startOffsetMinutes), durationMinutes));

        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.Conflict)
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
            Assert.Contains("overlaps", problem!.Title);
        }
    }

    [Fact]
    public async Task Long_interview_that_started_earlier_still_counts_as_an_overlap()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        await ReadAsync(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am, 480))); // 10:00-18:00

        var response = await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddHours(7.5), 60));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Different_interviewers_can_be_booked_at_the_same_time()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        await ReadAsync(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am)));

        // The hiring manager interviews another candidate at the same time.
        var response = await client.BookAsync(org.SecondCandidateId, Request(org.HiringManagerIds[0], Tomorrow10Am));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Overlap_check_is_per_organisation()
    {
        var acme = await factory.CreateOrgAsync();
        var globex = await factory.CreateOrgAsync();
        await ReadAsync(await factory.CreateClientFor(acme.OrgId, acme.RecruiterId)
            .BookAsync(acme.CandidateId, Request(acme.InterviewerId, Tomorrow10Am)));

        var response = await factory.CreateClientFor(globex.OrgId, globex.RecruiterId)
            .BookAsync(globex.CandidateId, Request(globex.InterviewerId, Tomorrow10Am));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // ---- Candidate overlap ----

    [Fact]
    public async Task Candidate_cannot_be_in_two_overlapping_interviews_even_with_different_interviewers()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        await ReadAsync(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am, 60)));

        var response = await client.BookAsync(org.CandidateId, Request(org.HiringManagerIds[0], Tomorrow10Am.AddMinutes(30), 60));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Contains("candidate", problem!.Title);
    }

    [Fact]
    public async Task Candidate_can_have_back_to_back_interviews()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        await ReadAsync(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am, 60)));

        var response = await client.BookAsync(org.CandidateId, Request(org.HiringManagerIds[0], Tomorrow10Am.AddHours(1), 60));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task When_both_are_busy_the_interviewer_clash_is_reported()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        await ReadAsync(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am)));

        var response = await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddMinutes(15)));

        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("interviewer", problem!.Title);
    }

    [Fact]
    public async Task Another_candidate_is_free_to_be_booked_at_the_same_time()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        await ReadAsync(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am)));

        var response = await client.BookAsync(org.SecondCandidateId, Request(org.HiringManagerIds[0], Tomorrow10Am));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // ---- Contact history ----

    [Fact]
    public async Task Each_interview_keeps_the_contact_details_used_for_its_booking()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        await ReadAsync(await client.BookAsync(org.CandidateId,
            Request(org.InterviewerId, Tomorrow10Am, email: "carl@old.example", phone: "+447700900111")));
        await ReadAsync(await client.BookAsync(org.CandidateId,
            Request(org.InterviewerId, Tomorrow10Am.AddDays(1), email: "carl@new.example", phone: "+447700900222")));

        var listed = (await client.GetFromJsonAsync<List<InterviewResponse>>(InterviewsUrl(org.CandidateId)))!;
        Assert.Equal(["carl@old.example", "carl@new.example"], listed.Select(i => i.CandidateEmail));
        Assert.Equal(["+447700900111", "+447700900222"], listed.Select(i => i.CandidatePhone));

        var (storedEmails, candidate) = await factory.InOrgAsync(org.OrgId, async db => (
            await db.Interviews.OrderBy(i => i.ScheduledAtUtc).Select(i => i.CandidateEmail).ToListAsync(),
            await db.Candidates.SingleAsync(c => c.Id == org.CandidateId)));
        Assert.Equal(["carl@old.example", "carl@new.example"], storedEmails);
        Assert.Equal("carl@new.example", candidate.Email); // the candidate holds the latest
    }

    // ---- Idempotency ----

    [Fact]
    public async Task Retry_with_the_same_key_returns_the_first_response_without_booking_again()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        var request = Request(org.InterviewerId, Tomorrow10Am);

        var first = await client.BookAsync(org.CandidateId, request, "booking-1");
        var retry = await client.BookAsync(org.CandidateId, request, "booking-1");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.False(first.IsReplay());
        Assert.True(retry.IsReplay());
        Assert.Equal(await first.Content.ReadAsStringAsync(), await retry.Content.ReadAsStringAsync());
        Assert.Equal(first.Headers.Location, retry.Headers.Location);

        var (interviews, outbox) = await factory.InOrgAsync(org.OrgId, async db =>
            (await db.Interviews.CountAsync(), await db.OutboxMessages.CountAsync()));
        Assert.Equal(1, interviews);
        Assert.Equal(2, outbox); // one email and one SMS, not two of each
    }

    [Fact]
    public async Task Same_request_written_differently_counts_as_a_retry()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        await ReadAsync(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am), "booking-1"));
        var retry = await client.BookAsync(org.CandidateId, new
        {
            interviewerId = org.InterviewerId,
            scheduledAt = Tomorrow10Am.AddHours(1).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "+01:00", // same instant
            durationMinutes = 60, // the default, now explicit
            candidateEmail = "carl@example.com",
            candidatePhone = "+447700900123",
        }, "booking-1");

        Assert.Equal(HttpStatusCode.Created, retry.StatusCode);
        Assert.True(retry.IsReplay());
    }

    [Fact]
    public async Task Same_key_with_a_different_request_is_rejected()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        await ReadAsync(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am), "booking-1"));

        var reused = await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddDays(1)), "booking-1");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
        Assert.Equal(1, await factory.InOrgAsync(org.OrgId, db => db.Interviews.CountAsync()));
    }

    [Fact]
    public async Task Keys_are_scoped_to_the_organisation()
    {
        var acme = await factory.CreateOrgAsync();
        var globex = await factory.CreateOrgAsync();

        var acmeResponse = await factory.CreateClientFor(acme.OrgId, acme.RecruiterId)
            .BookAsync(acme.CandidateId, Request(acme.InterviewerId, Tomorrow10Am), "shared-key");
        var globexResponse = await factory.CreateClientFor(globex.OrgId, globex.RecruiterId)
            .BookAsync(globex.CandidateId, Request(globex.InterviewerId, Tomorrow10Am), "shared-key");

        Assert.Equal(HttpStatusCode.Created, acmeResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Created, globexResponse.StatusCode);
        Assert.False(globexResponse.IsReplay());
        Assert.NotEqual((await ReadAsync(acmeResponse)).Id, (await ReadAsync(globexResponse)).Id);
    }

    [Fact]
    public async Task Failed_booking_is_not_remembered_so_a_retry_is_evaluated_again()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        var request = Request(org.InterviewerId, Tomorrow10Am);

        var failed = await client.BookAsync(Guid.NewGuid(), request, "booking-1"); // unknown candidate
        var fixedUp = await client.BookAsync(org.CandidateId, request, "booking-2");

        Assert.Equal(HttpStatusCode.NotFound, failed.StatusCode);
        Assert.Equal(HttpStatusCode.Created, fixedUp.StatusCode);
        Assert.Equal(0, await factory.InOrgAsync(org.OrgId, db => db.IdempotencyRecords.CountAsync(r => r.Key == "booking-1")));
    }

    [Theory]
    [InlineData("has space")]
    [InlineData("caf\u00e9")]
    public async Task Malformed_key_is_rejected(string key)
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        var response = await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am), key);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await factory.InOrgAsync(org.OrgId, db => db.Interviews.CountAsync()));
    }

    [Fact]
    public async Task Empty_key_is_rejected_rather_than_ignored()
    {
        var org = await factory.CreateOrgAsync();

        // HttpClient through the test server drops a header with an empty value, so set it on the request directly.
        var context = await factory.Server.SendAsync(http =>
        {
            http.Request.Method = HttpMethods.Post;
            http.Request.Path = InterviewsUrl(org.CandidateId);
            http.Request.Headers[DevelopmentHeaderAuthenticationHandler.OrgIdHeader] = org.OrgId.ToString();
            http.Request.Headers[DevelopmentHeaderAuthenticationHandler.UserIdHeader] = org.RecruiterId.ToString();
            http.Request.Headers[InterviewsController.IdempotencyKeyHeader] = string.Empty;
            http.Request.ContentType = "application/json";
            http.Request.Body = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(
                Request(org.InterviewerId, Tomorrow10Am), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        });

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        Assert.Equal(0, await factory.InOrgAsync(org.OrgId, db => db.Interviews.CountAsync()));
    }

    [Fact]
    public async Task Overlong_key_is_rejected()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        var response = await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am), new string('k', 256));

        await AssertValidationErrorAsync(response, "Idempotency-Key");
    }

    [Fact]
    public async Task Without_a_key_each_request_is_a_new_booking()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        await ReadAsync(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am)));
        await ReadAsync(await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddHours(2))));

        Assert.Equal(2, await factory.InOrgAsync(org.OrgId, db => db.Interviews.CountAsync()));
    }

    private static async Task<InterviewResponse> ReadAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<InterviewResponse>())!;
    }

    private static async Task AssertValidationErrorAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains(problem!.Errors.Keys, key => key.Equals(field, StringComparison.OrdinalIgnoreCase));
    }
}

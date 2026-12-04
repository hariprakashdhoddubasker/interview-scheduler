using System.Net;
using System.Net.Http.Json;
using InterviewScheduler.Domain;
using InterviewScheduler.Interviews;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static InterviewScheduler.Tests.BookingTestClient;

namespace InterviewScheduler.Tests;

public sealed class AuthorizationTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    public async Task Recruiter_can_book()
    {
        var org = await factory.CreateOrgAsync();

        var response = await factory.CreateClientFor(org.OrgId, org.RecruiterId)
            .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Hiring_manager_can_book()
    {
        var org = await factory.CreateOrgAsync();

        var response = await factory.CreateClientFor(org.OrgId, org.HiringManagerIds[0])
            .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Interviewer_cannot_book_but_can_still_see_interviews()
    {
        var org = await factory.CreateOrgAsync();
        var interviewer = factory.CreateClientFor(org.OrgId, org.InterviewerId);

        var post = await interviewer.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am));
        var get = await interviewer.GetAsync(InterviewsUrl(org.CandidateId));

        Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Assert.Equal(0, await factory.InOrgAsync(org.OrgId, db => db.Interviews.CountAsync()));
    }

    [Fact]
    public async Task Forbidden_is_decided_before_the_request_body_is_looked_at()
    {
        var org = await factory.CreateOrgAsync();

        var response = await factory.CreateClientFor(org.OrgId, org.InterviewerId)
            .BookAsync(org.CandidateId, new { scheduledAt = "not a date" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Role_comes_from_the_users_table_so_a_change_applies_to_the_next_request()
    {
        var org = await factory.CreateOrgAsync();
        var recruiter = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        Assert.Equal(HttpStatusCode.Created,
            (await recruiter.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am))).StatusCode);

        await factory.SetRoleAsync(org.OrgId, org.RecruiterId, UserRole.Interviewer); // same token, new role

        var afterDemotion = await recruiter.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddDays(1)));
        Assert.Equal(HttpStatusCode.Forbidden, afterDemotion.StatusCode);
    }

    [Fact]
    public async Task Idempotent_replay_still_requires_permission_to_book()
    {
        var org = await factory.CreateOrgAsync();
        var request = Request(org.InterviewerId, Tomorrow10Am);
        await factory.CreateClientFor(org.OrgId, org.RecruiterId).BookAsync(org.CandidateId, request, "booking-1");

        var byInterviewer = await factory.CreateClientFor(org.OrgId, org.InterviewerId)
            .BookAsync(org.CandidateId, request, "booking-1");

        Assert.Equal(HttpStatusCode.Forbidden, byInterviewer.StatusCode);
        Assert.False(byInterviewer.IsReplay());
    }

    [Fact]
    public async Task Interviewer_must_have_the_interviewer_or_hiring_manager_role()
    {
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);

        var recruiterAsInterviewer = await client.BookAsync(org.CandidateId, Request(org.RecruiterId, Tomorrow10Am));
        var hiringManagerAsInterviewer = await client.BookAsync(
            org.CandidateId, Request(org.HiringManagerIds[0], Tomorrow10Am.AddDays(1)));

        Assert.Equal(HttpStatusCode.BadRequest, recruiterAsInterviewer.StatusCode);
        var problem = await recruiterAsInterviewer.Content.ReadFromJsonAsync<ValidationProblemDetails>();
        Assert.Contains("role", Assert.Single(problem!.Errors[nameof(BookInterviewRequest.InterviewerId)]));
        Assert.Equal(HttpStatusCode.Created, hiringManagerAsInterviewer.StatusCode);
    }
}

using System.Net;
using InterviewScheduler.Outbox;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using static InterviewScheduler.Tests.BookingTestClient;

namespace InterviewScheduler.Tests;

/// <summary>
/// Candidate contact details must never reach the logs, at any level. Every framework and app category is turned up
/// to Trace, then the booking paths that handle them are run: success, replay, overlap, validation failures,
/// a concurrency retry and the notification outbox. Every message and exception is searched for the values.
/// </summary>
public sealed class PiiLoggingTests : IDisposable
{
    private const string Email = "pii.probe.7f3a@example.com";
    private const string Phone = "+447700987654";
    private const string BadEmail = "pii.probe.bad@@example.com";
    private const string BadPhone = "+4477009876ZZ";

    private readonly OverlapCheckBarrier _barrier = new(participants: 2);
    private readonly ApiFactory _factory;

    public PiiLoggingTests()
    {
        _factory = new ApiFactory
        {
            Interceptors = [_barrier],
            Configure = builder =>
            {
                builder.UseSetting("Logging:LogLevel:Default", "Trace");
                builder.UseSetting("Logging:LogLevel:Microsoft", "Trace");
                builder.UseSetting("Logging:LogLevel:Microsoft.AspNetCore", "Trace");
                builder.UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore", "Trace");
                builder.UseSetting("Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command", "Trace");
            },
        };
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Candidate_email_and_phone_never_appear_in_any_log()
    {
        var org = await _factory.CreateOrgAsync();
        var client = _factory.CreateClientFor(org.OrgId, org.RecruiterId);

        // A concurrency race for free slots of one interviewer: both succeed, but one loses the first save and retries,
        // so the retry path and EF's failed-save logging run. (Free slots, so which one wins cannot change the outcome.)
        var raced = await Task.WhenAll(
            client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am, 60, Email, Phone), "pii-1"),
            _factory.CreateClientFor(org.OrgId, org.RecruiterId)
                .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddHours(2), 60, Email, Phone)));
        Assert.All(raced, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));

        // Replay, overlap, and invalid contact details.
        Assert.True((await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am, 60, Email, Phone), "pii-1")).IsReplay());
        Assert.Equal(HttpStatusCode.Conflict,
            (await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am, 60, Email, Phone))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddDays(1), 60, BadEmail, Phone))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am.AddDays(1), 60, Email, BadPhone))).StatusCode);

        // Listing (the response carries the details) and delivering the notifications.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(InterviewsUrl(org.CandidateId))).StatusCode);
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchPendingAsync(CancellationToken.None);
        }

        var logs = _factory.Logs.Entries;

        // Make sure verbose framework logging really was captured, so an empty result means something.
        Assert.Contains(logs, e => e.Category.StartsWith("Microsoft.EntityFrameworkCore.Database.Command"));
        Assert.Contains(logs, e => e.Category.StartsWith("Microsoft.AspNetCore.Mvc"));
        Assert.Contains(logs, e => e.EventId == 2003); // the retry happened

        foreach (var secret in new[] { Email, Phone, Phone.TrimStart('+'), "7700987654", BadEmail, BadPhone })
        {
            var leaks = logs.Where(e => e.FullText.Contains(secret, StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.True(leaks.Count == 0,
                $"'{secret}' was logged by: " + string.Join(", ", leaks.Select(e => $"{e.Category} ({e.Level}, event {e.EventId})").Distinct()));
        }
    }
}

public sealed class RedactionTests
{
    [Fact]
    public void Types_carrying_contact_details_redact_them_when_turned_into_text()
    {
        var request = BookingTestClient.Request(Guid.NewGuid(), BookingTestClient.Tomorrow10Am, 30, "carl@example.com", "+447700900123");
        var response = new InterviewScheduler.Interviews.InterviewResponse(
            Guid.NewGuid(), Guid.NewGuid(), BookingTestClient.Tomorrow10Am, 30, BookingTestClient.Tomorrow10Am.AddMinutes(30),
            new InterviewScheduler.Interviews.InterviewerResponse(Guid.NewGuid(), "Ivan"),
            "carl@example.com", "+447700900123", Guid.NewGuid(), BookingTestClient.Tomorrow10Am);

        foreach (var text in new[] { request.ToString(), response.ToString() })
        {
            Assert.DoesNotContain("carl@example.com", text);
            Assert.DoesNotContain("447700900123", text);
            Assert.Contains("[redacted]", text);
        }

        Assert.Contains("DurationMinutes = 30", request.ToString()); // the rest stays useful
    }
}

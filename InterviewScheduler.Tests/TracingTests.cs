using System.Diagnostics;
using System.Net;
using InterviewScheduler.Observability;
using InterviewScheduler.Outbox;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static InterviewScheduler.Tests.BookingTestClient;

namespace InterviewScheduler.Tests;

/// <summary>
/// "The hiring manager says no SMS came": from the booking's correlation id (in its response, on the interview row
/// and in every log line) to the outbox messages, their delivery attempts and the HTTP calls to notify.
/// </summary>
public sealed class TracingTests
{
    private const string Email = "carl@example.com";
    private const string Phone = "+447700900123";

    [Fact]
    public async Task One_trace_and_correlation_id_run_from_the_booking_request_through_the_outbox_to_the_notify_call()
    {
        await using var notify = await FakeNotifyServer.StartAsync();
        using var factory = new ApiFactory
        {
            UseRealNotifyClient = true,
            Configure = builder => builder.UseSetting("Notify:BaseUrl", notify.BaseUrl.ToString()),
        };
        var org = await factory.CreateOrgAsync();

        var response = await factory.CreateClientFor(org.OrgId, org.RecruiterId)
            .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am, email: Email, phone: Phone));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        // With no correlation id sent, it is the request's trace id: one id for the database, logs and tracing.
        var correlationId = Assert.Single(response.Headers.GetValues(CorrelationId.HeaderName));
        var traceId = ActivityTraceId.CreateFromString(correlationId);
        var booking = Assert.Single(factory.SpansOf(traceId), s => s.OperationName == "interview.book");
        Assert.Equal(correlationId, booking.GetTagItem(SchedulerTelemetry.Tags.CorrelationId));
        Assert.Contains(factory.SpansOf(traceId), s => s.SpanId == booking.ParentSpanId && s.DisplayName.StartsWith("POST", StringComparison.Ordinal));

        var (interview, messages) = await factory.InOrgAsync(org.OrgId, async db =>
            (await db.Interviews.SingleAsync(), await db.OutboxMessages.OrderBy(m => m.Type).ToListAsync()));
        Assert.Equal(correlationId, interview.CorrelationId);
        Assert.Equal(2, messages.Count);
        Assert.All(messages, m =>
        {
            Assert.Equal(correlationId, m.CorrelationId);
            Assert.Equal(booking.Id, m.TraceParent);
        });
        Assert.Contains(factory.Logs.WithEventId(2001), e => Equals(e.Scopes.GetValueOrDefault("CorrelationId"), correlationId));

        // The worker delivers later, in another process in production: no ambient trace, only what the row carries.
        Assert.Equal(2, await DispatchAsync(factory));

        Assert.Equal(2, notify.Calls.Count);
        Assert.All(notify.Calls, call =>
        {
            Assert.Equal(correlationId, call.Headers[CorrelationId.HeaderName]);
            Assert.Equal(traceId.ToHexString(), call.Headers["traceparent"].Split('-')[1]);
        });
        Assert.Equivalent(
            messages.Select(m => m.Id.ToString()),
            notify.Calls.Select(c => c.Headers["Idempotency-Key"]));

        var spans = factory.SpansOf(traceId);
        var deliveries = spans.Where(s => s.OperationName.StartsWith("outbox.deliver", StringComparison.Ordinal)).ToList();
        Assert.Equal(["outbox.deliver notification.email", "outbox.deliver notification.sms"], deliveries.Select(d => d.OperationName).Order());
        Assert.All(deliveries, delivery =>
        {
            Assert.Equal(booking.SpanId, delivery.ParentSpanId);
            Assert.Equal("delivered", delivery.GetTagItem(SchedulerTelemetry.Tags.OutboxOutcome));
            Assert.Equal(correlationId, delivery.GetTagItem(SchedulerTelemetry.Tags.CorrelationId));
            Assert.Contains(spans, s => s.Kind == ActivityKind.Client && s.ParentSpanId == delivery.SpanId);
        });

        // Contact details are never span names or tags (the HTTP spans carry the notify URL, not the payload).
        Assert.All(spans, span =>
        {
            Assert.DoesNotContain(Phone, span.DisplayName);
            Assert.All(span.TagObjects, tag =>
            {
                Assert.DoesNotContain(Email, tag.Value?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(Phone, tag.Value?.ToString() ?? "");
            });
        });
    }

    [Fact]
    public async Task A_failed_delivery_is_logged_and_traced_with_the_correlation_id()
    {
        using var factory = new ApiFactory();
        var org = await factory.CreateOrgAsync();
        var response = await factory.CreateClientFor(org.OrgId, org.RecruiterId)
            .BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am));
        var correlationId = response.Headers.GetValues(CorrelationId.HeaderName).Single();
        factory.Notifications.FailWith = new HttpRequestException("notify.internal unreachable");

        Assert.Equal(2, await DispatchAsync(factory));

        var failures = factory.Logs.Entries.Where(e => e.Category.EndsWith(nameof(OutboxDispatcher), StringComparison.Ordinal)
            && e.Level >= Microsoft.Extensions.Logging.LogLevel.Warning).ToList();
        Assert.Equal(2, failures.Count);
        Assert.All(failures, e =>
        {
            Assert.Equal(correlationId, e.Scopes["CorrelationId"]);
            Assert.True(e.Scopes.ContainsKey("OutboxMessageId"));
        });

        var deliveries = factory.SpansOf(ActivityTraceId.CreateFromString(correlationId))
            .Where(s => s.OperationName.StartsWith("outbox.deliver", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, deliveries.Count);
        Assert.All(deliveries, d =>
        {
            Assert.Equal(ActivityStatusCode.Error, d.Status);
            Assert.Equal("failed", d.GetTagItem(SchedulerTelemetry.Tags.OutboxOutcome));
            Assert.Equal(1, d.GetTagItem(SchedulerTelemetry.Tags.OutboxAttempt));
        });
    }

    [Fact]
    public async Task A_correlation_id_sent_by_the_caller_is_kept_end_to_end()
    {
        using var factory = new ApiFactory();
        var org = await factory.CreateOrgAsync();
        var client = factory.CreateClientFor(org.OrgId, org.RecruiterId);
        client.DefaultRequestHeaders.Add(CorrelationId.HeaderName, "ticket-4711.retry_2");

        var response = await client.BookAsync(org.CandidateId, Request(org.InterviewerId, Tomorrow10Am));
        await DispatchAsync(factory);

        Assert.Equal("ticket-4711.retry_2", response.Headers.GetValues(CorrelationId.HeaderName).Single());
        var interview = await factory.InOrgAsync(org.OrgId, db => db.Interviews.SingleAsync());
        Assert.Equal("ticket-4711.retry_2", interview.CorrelationId);
        Assert.All(factory.Notifications.Emails, e => Assert.Equal("ticket-4711.retry_2", e.Context.CorrelationId));
        Assert.All(factory.Notifications.Sms, s => Assert.Equal("ticket-4711.retry_2", s.Context.CorrelationId));
    }

    [Theory]
    [InlineData("has spaces")]
    [InlineData("forged\"}, {\"level\":\"x")]
    [InlineData("éclair")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")] // 65
    public async Task An_unsafe_correlation_id_is_replaced_not_passed_on(string unsafeId)
    {
        using var factory = new ApiFactory();
        var org = await factory.CreateOrgAsync();
        var request = new HttpRequestMessage(HttpMethod.Get, InterviewsUrl(org.CandidateId));
        request.Headers.TryAddWithoutValidation(CorrelationId.HeaderName, unsafeId);

        var response = await factory.CreateClientFor(org.OrgId, org.RecruiterId).SendAsync(request);

        var returned = response.Headers.GetValues(CorrelationId.HeaderName).Single();
        Assert.NotEqual(unsafeId, returned);
        Assert.Matches("^[0-9a-f]{32}$", returned);
    }

    [Fact]
    public async Task Error_responses_carry_the_correlation_id_too()
    {
        using var factory = new ApiFactory();
        var org = await factory.CreateOrgAsync();

        var response = await factory.CreateClientFor(org.OrgId, org.RecruiterId)
            .BookAsync(Guid.NewGuid(), Request(org.InterviewerId, Tomorrow10Am));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.True(response.Headers.Contains(CorrelationId.HeaderName));
    }

    private static async Task<int> DispatchAsync(ApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchPendingAsync(CancellationToken.None);
    }
}

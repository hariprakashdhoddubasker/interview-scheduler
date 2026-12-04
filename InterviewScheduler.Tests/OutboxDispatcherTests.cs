using System.Diagnostics.Metrics;
using System.Net.Http.Json;
using InterviewScheduler.Domain;
using InterviewScheduler.Interviews;
using InterviewScheduler.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;

namespace InterviewScheduler.Tests;

/// <summary>
/// One factory (and database) per test: the dispatcher works across all organisations,
/// so tests sharing a database would deliver each other's messages.
/// </summary>
public sealed class OutboxDispatcherTests : IAsyncLifetime
{
    private readonly ApiFactory _factory = new();
    private TestOrg _org = null!;

    public async Task InitializeAsync()
    {
        _org = await _factory.CreateOrgAsync();
        var client = _factory.CreateClientFor(_org.OrgId, _org.RecruiterId);
        var response = await client.PostAsJsonAsync($"/api/candidates/{_org.CandidateId}/interviews", new BookInterviewRequest
        {
            InterviewerId = _org.InterviewerId,
            ScheduledAt = ApiFactory.Now.UtcDateTime.AddDays(3),
            CandidateEmail = "carl@example.com",
            CandidatePhone = "+447700900123",
        });
        response.EnsureSuccessStatusCode();
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Sends_the_hiring_manager_email_and_sms_once_with_the_message_id_as_idempotency_key()
    {
        using var deliveryLag = Collect<double>("outbox.message.delivery_lag");
        _factory.Clock.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(2, await DispatchAsync());
        Assert.Equal(0, await DispatchAsync());

        var (email, emailContext) = Assert.Single(_factory.Notifications.Emails);
        var (sms, smsContext) = Assert.Single(_factory.Notifications.Sms);
        var (emailKey, smsKey) = (emailContext.IdempotencyKey, smsContext.IdempotencyKey);
        Assert.Equal("hana0@example.com", email.To);
        Assert.Contains("Carl Candidate", email.Body);
        Assert.Contains("Ivan Interviewer", email.Body);
        Assert.Equal("+447700900000", sms.To);

        var messages = await OutboxAsync();
        Assert.All(messages, m => Assert.NotNull(m.ProcessedAtUtc));
        Assert.Equivalent(messages.Select(m => m.Id.ToString()), new[] { emailKey, smsKey });

        Assert.Equal([5d, 5d], deliveryLag.GetMeasurementSnapshot().Select(m => m.Value));
        Assert.DoesNotContain(_factory.Logs.Entries, e => e.Level >= LogLevel.Warning && e.Category.EndsWith("OutboxDispatcher"));
    }

    [Fact]
    public async Task Failed_send_is_retried_after_a_backoff_and_then_delivered()
    {
        _factory.Notifications.FailWith = new HttpRequestException("notify.internal unreachable");

        Assert.Equal(2, await DispatchAsync());
        Assert.Equal(0, await DispatchAsync()); // backing off

        var failed = await OutboxAsync();
        Assert.All(failed, m =>
        {
            Assert.Null(m.ProcessedAtUtc);
            Assert.Equal(1, m.AttemptCount);
            Assert.Contains("unreachable", m.LastError);
            Assert.Null(m.LockToken);
        });

        _factory.Notifications.FailWith = null;
        _factory.Clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(2, await DispatchAsync());
        Assert.All(await OutboxAsync(), m => Assert.NotNull(m.ProcessedAtUtc));
    }

    [Fact]
    public async Task Message_is_dead_lettered_after_max_attempts()
    {
        using var deadLettered = Collect<long>("outbox.message.dead_lettered");
        _factory.Notifications.FailWith = new HttpRequestException("down");

        for (var attempt = 0; attempt < 3; attempt++) // Outbox:MaxAttempts is 3 in ApiFactory
        {
            Assert.Equal(2, await DispatchAsync());
            _factory.Clock.Advance(TimeSpan.FromHours(1));
        }

        _factory.Notifications.FailWith = null;
        Assert.Equal(0, await DispatchAsync());
        Assert.All(await OutboxAsync(), m => Assert.Equal(3, m.AttemptCount));

        var counted = deadLettered.GetMeasurementSnapshot();
        Assert.Equal(2, counted.Sum(m => m.Value));
        Assert.Equivalent(
            new[] { OutboxMessageTypes.Email, OutboxMessageTypes.Sms },
            counted.Select(m => m.Tags["outbox.message.type"]));
        Assert.Equal(2, _factory.Logs.WithEventId(1003).Count);
    }

    [Fact]
    public async Task Lease_expiring_mid_send_is_logged_as_a_warning_and_the_message_is_still_marked_delivered()
    {
        using var leaseExpired = Collect<long>("outbox.lease.expired");
        _factory.Notifications.OnSend = () =>
        {
            _factory.Clock.Advance(TimeSpan.FromMinutes(3)); // a send slower than the 2 minute lease
            return Task.CompletedTask;
        };

        Assert.Equal(2, await DispatchAsync());

        Assert.All(await OutboxAsync(), m => Assert.NotNull(m.ProcessedAtUtc));
        var warnings = _factory.Logs.WithEventId(1006);
        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w =>
        {
            Assert.Equal(LogLevel.Warning, w.Level);
            Assert.Contains("expired mid-send", w.Message);
        });
        Assert.Equal(2, leaseExpired.GetMeasurementSnapshot().Sum(m => m.Value));
    }

    [Fact]
    public async Task Message_taken_over_by_another_instance_mid_send_is_left_to_that_instance()
    {
        using var leaseExpired = Collect<long>("outbox.lease.expired");
        var otherInstance = Guid.NewGuid();
        _factory.Notifications.OnSend = async () =>
        {
            // While the first message is being sent, its lease runs out and another instance reclaims the
            // whole batch, including the second message, which has not been sent yet.
            _factory.Clock.Advance(TimeSpan.FromMinutes(3));
            await using var scope = _factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<InterviewScheduler.Persistence.SchedulerDbContext>();
            await db.OutboxMessages.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(m => m.LockToken, otherInstance));
        };

        Assert.Equal(2, await DispatchAsync());

        Assert.Equal(1, _factory.Notifications.SendCount); // the second message was not sent a second time
        Assert.All(await OutboxAsync(), m =>
        {
            Assert.Null(m.ProcessedAtUtc); // ownership stays with the other instance
            Assert.Equal(otherInstance, m.LockToken);
        });
        Assert.Contains("may be delivered twice", Assert.Single(_factory.Logs.WithEventId(1005)).Message);
        Assert.Single(_factory.Logs.WithEventId(1004));
        Assert.Equal(2, leaseExpired.GetMeasurementSnapshot().Sum(m => m.Value));
    }

    [Fact]
    public async Task Message_claimed_by_another_instance_is_not_sent_until_its_lease_expires()
    {
        // Simulate another instance holding the batch.
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<InterviewScheduler.Persistence.SchedulerDbContext>();
            var leaseUntil = ApiFactory.Now.UtcDateTime.AddMinutes(2);
            await db.OutboxMessages.IgnoreQueryFilters().ExecuteUpdateAsync(s => s
                .SetProperty(m => m.LockToken, Guid.NewGuid())
                .SetProperty(m => m.NextAttemptAtUtc, leaseUntil));
        }

        Assert.Equal(0, await DispatchAsync());

        _factory.Clock.Advance(TimeSpan.FromMinutes(3)); // the other instance died
        Assert.Equal(2, await DispatchAsync());
    }

    private MetricCollector<T> Collect<T>(string instrument)
        where T : struct
    {
        _factory.Services.GetRequiredService<OutboxMetrics>();
        return new MetricCollector<T>(
            _factory.Services.GetRequiredService<IMeterFactory>(), OutboxMetrics.MeterName, instrument, _factory.Clock);
    }

    private async Task<int> DispatchAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchPendingAsync(CancellationToken.None);
    }

    private Task<List<OutboxMessage>> OutboxAsync() =>
        _factory.InOrgAsync(_org.OrgId, db => db.OutboxMessages.AsNoTracking().ToListAsync());
}

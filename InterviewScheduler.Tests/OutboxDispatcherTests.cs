using System.Net.Http.Json;
using InterviewScheduler.Domain;
using InterviewScheduler.Interviews;
using InterviewScheduler.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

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
        Assert.Equal(2, await DispatchAsync());
        Assert.Equal(0, await DispatchAsync());

        var (email, emailKey) = Assert.Single(_factory.Notifications.Emails);
        var (sms, smsKey) = Assert.Single(_factory.Notifications.Sms);
        Assert.Equal("hana0@example.com", email.To);
        Assert.Contains("Carl Candidate", email.Body);
        Assert.Contains("Ivan Interviewer", email.Body);
        Assert.Equal("+447700900000", sms.To);

        var messages = await OutboxAsync();
        Assert.All(messages, m => Assert.NotNull(m.ProcessedAtUtc));
        Assert.Equivalent(messages.Select(m => m.Id.ToString()), new[] { emailKey, smsKey });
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
        _factory.Notifications.FailWith = new HttpRequestException("down");

        for (var attempt = 0; attempt < 3; attempt++) // Outbox:MaxAttempts is 3 in ApiFactory
        {
            Assert.Equal(2, await DispatchAsync());
            _factory.Clock.Advance(TimeSpan.FromHours(1));
        }

        _factory.Notifications.FailWith = null;
        Assert.Equal(0, await DispatchAsync());
        Assert.All(await OutboxAsync(), m => Assert.Equal(3, m.AttemptCount));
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

    private async Task<int> DispatchAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchPendingAsync(CancellationToken.None);
    }

    private Task<List<OutboxMessage>> OutboxAsync() =>
        _factory.InOrgAsync(_org.OrgId, db => db.OutboxMessages.AsNoTracking().ToListAsync());
}

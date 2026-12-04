using InterviewScheduler.Outbox;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace InterviewScheduler.Tests;

public sealed class OutboxCleanupTests : IDisposable
{
    private static readonly DateTime Now = ApiFactory.Now.UtcDateTime;

    // A batch size of 2 makes the cleaner loop over several batches.
    private readonly ApiFactory _factory = new() { Configure = builder => builder.UseSetting("Outbox:CleanupBatchSize", "2") };

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Deletes_messages_delivered_over_30_days_ago_in_every_organisation_and_keeps_the_rest()
    {
        var acme = await _factory.CreateOrgAsync();
        var globex = await _factory.CreateOrgAsync();
        var expired = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            expired.Add(await _factory.AddOutboxMessageAsync(acme.OrgId, Now.AddDays(-40), processedAtUtc: Now.AddDays(-31)));
            expired.Add(await _factory.AddOutboxMessageAsync(globex.OrgId, Now.AddDays(-40), processedAtUtc: Now.AddDays(-31)));
        }

        var kept = new[]
        {
            await _factory.AddOutboxMessageAsync(acme.OrgId, Now.AddDays(-30), processedAtUtc: Now.AddDays(-29)),
            await _factory.AddOutboxMessageAsync(acme.OrgId, Now.AddDays(-40)), // still pending
            await _factory.AddOutboxMessageAsync(acme.OrgId, Now.AddDays(-40), attemptCount: 3), // dead-lettered
        };

        var deleted = await CleanAsync();

        Assert.Equal(expired.Count, deleted);
        var remaining = await RemainingIdsAsync();
        Assert.Equivalent(kept, remaining);
        Assert.Single(_factory.Logs.WithEventId(1101));
    }

    [Fact]
    public async Task Nothing_to_delete_is_a_quiet_no_op()
    {
        var org = await _factory.CreateOrgAsync();
        var recent = await _factory.AddOutboxMessageAsync(org.OrgId, Now.AddDays(-1), processedAtUtc: Now.AddDays(-1));

        Assert.Equal(0, await CleanAsync());
        Assert.Equal([recent], await RemainingIdsAsync());
        Assert.Empty(_factory.Logs.WithEventId(1101));
    }

    private async Task<int> CleanAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OutboxCleaner>().DeleteDeliveredAsync(CancellationToken.None);
    }

    private async Task<List<Guid>> RemainingIdsAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InterviewScheduler.Persistence.SchedulerDbContext>();
        return await db.OutboxMessages.IgnoreQueryFilters().Select(m => m.Id).ToListAsync();
    }
}

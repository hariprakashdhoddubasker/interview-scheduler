using System.Diagnostics.Metrics;
using InterviewScheduler.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;

namespace InterviewScheduler.Tests;

public sealed class OutboxMetricsTests : IDisposable
{
    private static readonly DateTime Now = ApiFactory.Now.UtcDateTime;

    private readonly ApiFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Backlog_gauges_report_pending_count_outbox_lag_and_dead_lettered_count()
    {
        var acme = await _factory.CreateOrgAsync();
        var globex = await _factory.CreateOrgAsync();
        await _factory.AddOutboxMessageAsync(acme.OrgId, Now.AddMinutes(-10));
        await _factory.AddOutboxMessageAsync(globex.OrgId, Now.AddMinutes(-2), attemptCount: 1); // retrying: still pending
        await _factory.AddOutboxMessageAsync(acme.OrgId, Now.AddDays(-1), attemptCount: 3); // dead-lettered (MaxAttempts 3)
        await _factory.AddOutboxMessageAsync(acme.OrgId, Now.AddDays(-1), processedAtUtc: Now.AddDays(-1)); // delivered

        using var pending = Collect<long>("outbox.pending.messages");
        using var lag = Collect<double>("outbox.pending.oldest_age");
        using var deadLettered = Collect<long>("outbox.dead_lettered.messages");

        await SampleAsync();
        pending.RecordObservableInstruments();
        lag.RecordObservableInstruments();
        deadLettered.RecordObservableInstruments();

        Assert.Equal(2, pending.LastMeasurement?.Value);
        Assert.Equal(600, lag.LastMeasurement?.Value);
        Assert.Equal(1, deadLettered.LastMeasurement?.Value);

        // The lag keeps growing between samples while nothing is delivered.
        _factory.Clock.Advance(TimeSpan.FromSeconds(60));
        lag.RecordObservableInstruments();
        Assert.Equal(660, lag.LastMeasurement?.Value);
    }

    [Fact]
    public async Task Empty_outbox_reports_zero_lag()
    {
        using var lag = Collect<double>("outbox.pending.oldest_age");

        await SampleAsync();
        lag.RecordObservableInstruments();

        Assert.Equal(0, lag.LastMeasurement?.Value);
    }

    [Fact]
    public async Task Gauges_stop_reporting_when_the_snapshot_goes_stale()
    {
        using var pending = Collect<long>("outbox.pending.messages");
        await SampleAsync();

        _factory.Clock.Advance(TimeSpan.FromSeconds(91)); // 3 x the 30s sampling interval
        pending.RecordObservableInstruments();

        Assert.Empty(pending.GetMeasurementSnapshot());
    }

    private MetricCollector<T> Collect<T>(string instrument)
        where T : struct
    {
        _factory.Services.GetRequiredService<OutboxMetrics>(); // creates the instruments
        return new MetricCollector<T>(
            _factory.Services.GetRequiredService<IMeterFactory>(), OutboxMetrics.MeterName, instrument, _factory.Clock);
    }

    private async Task SampleAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<OutboxBacklogSampler>().SampleAsync(CancellationToken.None);
    }
}

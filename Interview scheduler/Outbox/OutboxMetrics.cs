using System.Diagnostics.Metrics;
using Microsoft.Extensions.Options;

namespace InterviewScheduler.Outbox;

/// <summary>
/// Outbox instruments, on the "InterviewScheduler.Outbox" meter.
/// <list type="bullet">
/// <item><c>outbox.message.dead_lettered</c>: counter, messages that used up their attempts. Alert on any increase.</item>
/// <item><c>outbox.message.delivery_lag</c>: histogram (s), time from booking to delivery for each message.</item>
/// <item><c>outbox.lease.expired</c>: counter, sends that overran their lease (a duplicate send is possible).</item>
/// <item><c>outbox.pending.messages</c>: gauge, messages waiting to be delivered.</item>
/// <item><c>outbox.pending.oldest_age</c>: gauge (s), age of the oldest waiting message: the outbox lag.</item>
/// <item><c>outbox.dead_lettered.messages</c>: gauge, dead-lettered messages still in the table.</item>
/// </list>
/// The gauges come from a snapshot taken every <see cref="OutboxOptions.MetricsInterval"/> by
/// <see cref="OutboxBacklogSampler"/>. They stop reporting when the snapshot goes stale, so a broken sampler
/// shows as missing data rather than as a healthy-looking flat line.
/// </summary>
public sealed class OutboxMetrics
{
    public const string MeterName = "InterviewScheduler.Outbox";

    private const string TypeTag = "outbox.message.type";

    private readonly Counter<long> _deadLettered;
    private readonly Counter<long> _leaseExpired;
    private readonly Histogram<double> _deliveryLag;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _staleAfter;
    private BacklogSnapshot? _snapshot;

    public OutboxMetrics(IMeterFactory meterFactory, TimeProvider clock, IOptions<OutboxOptions> options)
    {
        _clock = clock;
        _staleAfter = options.Value.MetricsInterval * 3;

        var meter = meterFactory.Create(MeterName);
        _deadLettered = meter.CreateCounter<long>(
            "outbox.message.dead_lettered", "{message}", "Outbox messages that used up their delivery attempts.");
        _leaseExpired = meter.CreateCounter<long>(
            "outbox.lease.expired", "{message}", "Outbox sends that overran their lease; the message may be sent twice.");
        _deliveryLag = meter.CreateHistogram<double>(
            "outbox.message.delivery_lag", "s", "Time from an outbox message being written to it being delivered.");

        meter.CreateObservableGauge(
            "outbox.pending.messages", () => Observe(s => s.PendingCount), "{message}", "Outbox messages waiting to be delivered.");
        meter.CreateObservableGauge(
            "outbox.pending.oldest_age", ObserveOldestPendingAge, "s", "Age of the oldest outbox message waiting to be delivered.");
        meter.CreateObservableGauge(
            "outbox.dead_lettered.messages", () => Observe(s => s.DeadLetteredCount), "{message}", "Dead-lettered outbox messages in the table.");
    }

    public void RecordDelivered(string messageType, TimeSpan lag) =>
        _deliveryLag.Record(Math.Max(0, lag.TotalSeconds), new KeyValuePair<string, object?>(TypeTag, messageType));

    public void RecordDeadLettered(string messageType) =>
        _deadLettered.Add(1, new KeyValuePair<string, object?>(TypeTag, messageType));

    public void RecordLeaseExpired(string messageType) =>
        _leaseExpired.Add(1, new KeyValuePair<string, object?>(TypeTag, messageType));

    public void UpdateBacklog(long pendingCount, DateTime? oldestPendingCreatedAtUtc, long deadLetteredCount) =>
        Volatile.Write(ref _snapshot, new BacklogSnapshot(
            pendingCount, oldestPendingCreatedAtUtc, deadLetteredCount, _clock.GetUtcNow().UtcDateTime));

    private IEnumerable<Measurement<long>> Observe(Func<BacklogSnapshot, long> value)
    {
        var snapshot = CurrentSnapshot();
        return snapshot is null ? [] : [new Measurement<long>(value(snapshot))];
    }

    private IEnumerable<Measurement<double>> ObserveOldestPendingAge()
    {
        var snapshot = CurrentSnapshot();
        if (snapshot is null)
        {
            return [];
        }

        // Measured against now, not the snapshot time, so the lag keeps growing between samples while the outbox is stuck.
        var age = snapshot.OldestPendingCreatedAtUtc is { } oldest
            ? Math.Max(0, (_clock.GetUtcNow().UtcDateTime - oldest).TotalSeconds)
            : 0;
        return [new Measurement<double>(age)];
    }

    private BacklogSnapshot? CurrentSnapshot()
    {
        var snapshot = Volatile.Read(ref _snapshot);
        return snapshot is not null && _clock.GetUtcNow().UtcDateTime - snapshot.TakenAtUtc <= _staleAfter
            ? snapshot
            : null;
    }

    private sealed record BacklogSnapshot(
        long PendingCount, DateTime? OldestPendingCreatedAtUtc, long DeadLetteredCount, DateTime TakenAtUtc);
}

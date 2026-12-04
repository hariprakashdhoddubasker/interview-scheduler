using System.Collections.ObjectModel;
using System.Diagnostics;

namespace InterviewScheduler.Tests;

/// <summary>
/// Receives spans from the in-memory exporter. Listeners are process-wide, so spans from apps in tests running in
/// parallel can finish at the same moment: additions are locked.
/// </summary>
public sealed class SpanCollection : Collection<Activity>
{
    private readonly Lock _lock = new();

    public IReadOnlyList<Activity> Snapshot()
    {
        lock (_lock)
        {
            return [.. this];
        }
    }

    protected override void InsertItem(int index, Activity item)
    {
        lock (_lock)
        {
            base.InsertItem(index, item);
        }
    }
}

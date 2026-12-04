using System.Data.Common;
using InterviewScheduler.Interviews;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace InterviewScheduler.Tests;

/// <summary>
/// Forces the worst-case interleaving of concurrent bookings: the first <c>participants</c> overlap checks each wait
/// here, after reading the schedule, until all of them have read it. So every request sees "no overlap" before any of
/// them saves, exactly the race a select-then-insert would lose. Later overlap checks (retries) pass straight through.
/// </summary>
public sealed class OverlapCheckBarrier(int participants) : DbCommandInterceptor
{
    private readonly TaskCompletionSource _allArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _arrivals;

    /// <summary>Overlap checks run so far, retries included.</summary>
    public int Arrivals => Volatile.Read(ref _arrivals);

    public override async ValueTask<DbDataReader> ReaderExecutedAsync(
        DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.Contains(InterviewService.OverlapCheckTag, StringComparison.Ordinal))
        {
            var arrival = Interlocked.Increment(ref _arrivals);
            if (arrival <= participants)
            {
                if (arrival == participants)
                {
                    _allArrived.TrySetResult();
                }

                await _allArrived.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
        }

        return result;
    }
}

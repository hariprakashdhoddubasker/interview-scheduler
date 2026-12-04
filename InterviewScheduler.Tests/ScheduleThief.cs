using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace InterviewScheduler.Tests;

/// <summary>
/// Just before each booking saves, runs <see cref="Steal"/>, which changes the schedule under it, as a concurrent
/// booking would. Every attempt then loses on the schedule version, which is how a booking ends up "contended".
/// </summary>
public sealed class ScheduleThief : SaveChangesInterceptor
{
    public Func<Task>? Steal { get; set; }

    public int Thefts { get; private set; }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (Steal is not null)
        {
            Thefts++;
            await Steal();
        }

        return result;
    }
}

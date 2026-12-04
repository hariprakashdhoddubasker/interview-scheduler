using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace InterviewScheduler.Persistence;

/// <summary>
/// All DateTimes are stored as UTC. Databases drop DateTime.Kind, so restore it on read;
/// otherwise JSON would serialise times without the "Z" and clients would read them as local time.
/// </summary>
internal sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    toStore => toStore.Kind == DateTimeKind.Utc ? toStore : toStore.ToUniversalTime(),
    fromStore => DateTime.SpecifyKind(fromStore, DateTimeKind.Utc));

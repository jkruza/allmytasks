namespace AllMyTasks.Core.Views;

/// <summary>One row of the compact window: the segment and whether it is on right now.</summary>
/// <param name="Segment">The entry on its day.</param>
/// <param name="IsNow">A timed entry that has started and not ended, the "Now" marker.</param>
public sealed record CompactRow(DaySegment Segment, bool IsNow);

/// <summary>
/// The next few entries for the compact window (docs/design/compact-upcoming-window.md): the first rows of the
/// Upcoming list, plus how many tasks are overdue and how many more entries there are.
/// </summary>
public sealed record CompactUpcoming(IReadOnlyList<CompactRow> Rows, int OverdueCount, int MoreCount)
{
    public const int DefaultLimit = 8;
    public const int MinimumLimit = 3;
    public const int MaximumLimit = 20;

    public bool IsEmpty => Rows.Count == 0 && OverdueCount == 0;

    /// <summary>
    /// Takes the first <paramref name="limit"/> entries of <paramref name="list"/> in its order. Overdue tasks are only
    /// counted, never listed. A limit outside the allowed range is brought into it.
    /// </summary>
    public static CompactUpcoming Build(UpcomingList list, DateTimeOffset now, int limit = DefaultLimit)
    {
        ArgumentNullException.ThrowIfNull(list);
        limit = Math.Clamp(limit, MinimumLimit, MaximumLimit);
        var overdue = list.Groups.Where(g => g.Kind == DayGroupKind.Overdue).Sum(g => g.Segments.Count);
        var all = list.Groups.Where(g => g.Kind != DayGroupKind.Overdue).SelectMany(g => g.Segments).ToList();
        var rows = all.Take(limit).Select(s => new CompactRow(s, IsOn(s, now))).ToList();
        return new CompactUpcoming(rows, overdue, all.Count - rows.Count);
    }

    private static bool IsOn(DaySegment segment, DateTimeOffset now) =>
        !segment.IsAllDay && segment.Entry is EventEntry && segment.Start <= now && now < segment.End;
}

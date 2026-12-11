using System.Globalization;
using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Tasks;

namespace AllMyTasks.Core.Changes;

/// <summary>
/// The text form of what a pending change carries, so it can be stored: a due date, or a new event time. Dates and
/// instants use the invariant culture and ISO 8601, so the stored text does not depend on the user's settings.
/// </summary>
public static class ChangePayload
{
    private const string _round = "O";

    /// <summary>"none", "date:2026-12-14" or "at:2026-12-14T09:00:00.0000000+01:00|Europe/Warsaw" (zone optional).</summary>
    public static string EncodeDue(TaskDue? due) => due switch
    {
        null => "none",
        DueDate d => "date:" + d.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DueDateTime t => "at:" + t.At.ToString(_round, CultureInfo.InvariantCulture) + "|" + t.TimeZoneId,
        _ => throw new ArgumentException("Unknown due kind.", nameof(due)),
    };

    /// <summary>The inverse of <see cref="EncodeDue(TaskDue?)"/>. Returns false for text this version did not write.</summary>
    public static bool TryDecodeDue(string? text, out TaskDue? due)
    {
        due = null;
        if (text == "none")
        {
            return true;
        }

        if (text is not null && text.StartsWith("date:", StringComparison.Ordinal)
            && DateOnly.TryParseExact(text[5..], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            due = new DueDate(date);
            return true;
        }

        if (text is not null && text.StartsWith("at:", StringComparison.Ordinal))
        {
            var parts = text[3..].Split('|', 2);
            if (DateTimeOffset.TryParseExact(parts[0], _round, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
            {
                due = new DueDateTime(at, parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null);
                return true;
            }
        }

        return false;
    }

    /// <summary>"day:2026-12-14/2026-12-15" (start, exclusive end) or "span:START|END|zone|floating".</summary>
    public static string EncodeTime(EventTime time) => time switch
    {
        AllDayEvent a => "day:" + a.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "/" + a.EndExclusive.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimedEvent t => "span:" + t.Start.ToString(_round, CultureInfo.InvariantCulture) + "|" + t.End.ToString(_round, CultureInfo.InvariantCulture) + "|" + t.TimeZoneId + "|" + (t.IsFloating ? "1" : "0"),
        _ => throw new ArgumentException("Unknown event time kind.", nameof(time)),
    };

    /// <summary>The inverse of <see cref="EncodeTime(EventTime)"/>. Returns false for text this version did not write.</summary>
    public static bool TryDecodeTime(string? text, out EventTime? time)
    {
        time = null;
        try
        {
            if (text is not null && text.StartsWith("day:", StringComparison.Ordinal))
            {
                var days = text[4..].Split('/');
                if (days.Length == 2
                    && DateOnly.TryParseExact(days[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
                    && DateOnly.TryParseExact(days[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
                {
                    time = new AllDayEvent(start, end);
                    return true;
                }
            }

            if (text is not null && text.StartsWith("span:", StringComparison.Ordinal))
            {
                var parts = text[5..].Split('|');
                if (parts.Length == 4
                    && DateTimeOffset.TryParseExact(parts[0], _round, CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
                    && DateTimeOffset.TryParseExact(parts[1], _round, CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
                {
                    time = new TimedEvent(start, end, parts[2].Length > 0 ? parts[2] : null, parts[3] == "1");
                    return true;
                }
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            // End before start in stored text: treat as unreadable.
        }

        return false;
    }

    /// <summary>The version of an event as the user saw it, for conflict detection; null when the provider gave none.</summary>
    public static string? VersionOf(CalendarEvent calendarEvent)
    {
        Guard.NotNull(calendarEvent);
        return calendarEvent.LastModified?.ToUniversalTime().ToString(_round, CultureInfo.InvariantCulture);
    }
}

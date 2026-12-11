using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Tasks;

namespace AllMyTasks.Core.Changes;

/// <summary>Rules and arithmetic for moving an event or a task's date. Pure, so it is tested without a UI.</summary>
public static class EventReschedule
{
    /// <summary>Why an event cannot be moved from the app, or null when it can.</summary>
    /// <remarks>
    /// Repeating events (a series or one of its occurrences) are not moved: the right scope (this one, all, from here on)
    /// is a decision of its own. An event with other attendees is moved only by its organiser, because everyone is told.
    /// </remarks>
    public static string? WhyNot(CalendarEvent calendarEvent)
    {
        Guard.NotNull(calendarEvent);
        if (calendarEvent.Recurrence is not null || calendarEvent.Key.IsOverride)
        {
            return "Repeating events cannot be moved from the app yet.";
        }

        if (calendarEvent.Status == EventStatus.Cancelled)
        {
            return "This event is cancelled.";
        }

        var others = calendarEvent.Attendees.Count(a => !a.IsSelf) + Math.Max(0, calendarEvent.AttendeeCount - calendarEvent.Attendees.Count);
        if (others > 0 && calendarEvent.Organizer?.IsSelf != true)
        {
            return "Only the organiser can move an event that has other attendees.";
        }

        return null;
    }

    /// <summary>
    /// Moves the event to start on <paramref name="date"/> (and at <paramref name="startTime"/> for a timed event, in
    /// <paramref name="zone"/>), keeping its length.
    /// </summary>
    public static EventTime Move(EventTime time, DateOnly date, TimeOnly? startTime, TimeZoneInfo zone)
    {
        Guard.NotNull(time);
        Guard.NotNull(zone);
        switch (time)
        {
            case AllDayEvent a:
                return new AllDayEvent(date, date.AddDays(a.Days));
            case TimedEvent t:
                var length = t.End - t.Start;
                var wall = date.ToDateTime(startTime ?? TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(t.Start, zone).DateTime), DateTimeKind.Unspecified);
                while (zone.IsInvalidTime(wall))
                {
                    wall = wall.AddMinutes(30);
                }

                var start = new DateTimeOffset(wall, zone.GetUtcOffset(wall));
                return t with { Start = start, End = start + length, IsFloating = false };
            default:
                throw new ArgumentException("Unknown event time kind.", nameof(time));
        }
    }

    /// <summary>
    /// The due value after moving to <paramref name="date"/>: a date stays a date; a due time keeps its time of day as
    /// seen in <paramref name="zone"/>.
    /// </summary>
    public static TaskDue MoveDue(TaskDue? current, DateOnly date, TimeZoneInfo zone)
    {
        Guard.NotNull(zone);
        if (current is not DueDateTime timed)
        {
            return new DueDate(date);
        }

        var time = TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(timed.At, zone).DateTime);
        var wall = date.ToDateTime(time, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(wall))
        {
            wall = wall.AddMinutes(30);
        }

        return new DueDateTime(new DateTimeOffset(wall, zone.GetUtcOffset(wall)), timed.TimeZoneId);
    }
}

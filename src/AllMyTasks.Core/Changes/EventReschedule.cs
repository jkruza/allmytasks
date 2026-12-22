using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Tasks;

namespace AllMyTasks.Core.Changes;

/// <summary>Rules and arithmetic for moving an event or a task's date. Pure, so it is tested without a UI.</summary>
public static class EventReschedule
{
    /// <summary>Why an event cannot be moved from the app, or null when it can.</summary>
    /// <remarks>
    /// A repeating event is moved one occurrence at a time (see <see cref="KeyOf"/>); moving the whole series or "this and the
    /// following" changes what the series means and is not offered. An event with other attendees is moved only by its
    /// organiser, because everyone is told.
    /// </remarks>
    public static string? WhyNot(CalendarEvent calendarEvent)
    {
        Guard.NotNull(calendarEvent);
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
    /// The key a move of this occurrence is queued under. A single event, and an occurrence that already is an exception
    /// (<see cref="ItemKey.IsOverride"/>), use the key they have. A generated occurrence of a series uses the series' key with
    /// <see cref="ItemKey.RecurrenceId"/> set to the original start of the occurrence (midnight UTC for an all-day one).
    /// </summary>
    public static ItemKey KeyOf(EventOccurrence occurrence, TimeZoneInfo zone)
    {
        Guard.NotNull(occurrence);
        Guard.NotNull(zone);
        var calendarEvent = occurrence.Event;
        if (calendarEvent.Key.IsOverride || calendarEvent.Recurrence is null)
        {
            return calendarEvent.Key;
        }

        var recurrenceId = occurrence.Time is AllDayEvent allDay
            ? new DateTimeOffset(allDay.Start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
            : occurrence.Time.StartInstant(zone);
        return calendarEvent.Key with { RecurrenceId = recurrenceId };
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

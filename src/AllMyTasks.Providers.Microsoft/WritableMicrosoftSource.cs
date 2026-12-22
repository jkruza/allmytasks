using System.Globalization;
using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using Microsoft.Extensions.Logging;

namespace AllMyTasks.Providers.Microsoft;

/// <summary>
/// A Microsoft account the user allowed the app to change (<c>allowChanges</c>): single Outlook events can be moved. Asks Microsoft for
/// the <c>Calendars.ReadWrite</c> permission. Microsoft To Do is never written: it stays read-only whatever the switch says.
/// </summary>
internal sealed class WritableMicrosoftSource(
    string id,
    string displayName,
    GraphClient graph,
    MicrosoftAuth auth,
    bool calendars,
    bool todo,
    TimeZoneInfo displayZone,
    ILogger? logger = null,
    TimeProvider? timeProvider = null)
    : MicrosoftSource(id, displayName, graph, auth, calendars, todo, displayZone, logger, timeProvider, allowChanges: true), IWritableCalendarSource
{
    private const string _moveFields = "id,type,seriesMasterId,isCancelled,isOrganizer,isAllDay,lastModifiedDateTime,originalStartTimeZone,start,end,attendees";

    public async Task<WriteResult> RescheduleAsync(ItemKey key, EventTime newTime, string? baseVersion, Guid changeId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(newTime);
        if (key.SourceId != Id || key.IsOverride)
        {
            throw new SourceException("The event belongs to another source.");
        }

        var url = GraphClient.Api($"me/events/{Uri.EscapeDataString(key.ItemId)}?$select={_moveFields}");

        // Read first: the version check, the repeat and organiser rules, and the zone the event is kept in.
        EventDto current;
        try
        {
            current = await RetryAsync(ct => _graph.GetAsync(url, MicrosoftJson.Default.EventDto, CalendarPrefer, ct), cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (GraphNotFoundException)
        {
            return new WriteResult(WriteOutcome.NotFound);
        }

        if (current.IsCancelled)
        {
            return new WriteResult(WriteOutcome.NotFound);
        }

        // A single event, or one occurrence or exception of a series (Outlook stores each as its own event; changing an occurrence
        // makes it an exception). The series master itself, which carries the rule, is not moved.
        if (!IsMovable(current))
        {
            throw new SourceException("This is the whole repeating series in Outlook, so it was not moved from the app.");
        }

        if ((current.Attendees?.Count ?? 0) > 0 && !current.IsOrganizer)
        {
            throw new SourceException("Only the organiser can move an event that has other attendees.");
        }

        if (baseVersion is not null
            && DateTimeOffset.TryParse(baseVersion, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var seen)
            && Text.ParseInstant(current.LastModifiedDateTime) is { } remote
            && remote != seen)
        {
            throw new SourceConflictException("The event was changed in Outlook after you saw it. Retry to move it anyway, or discard this change.");
        }

        var patch = Patch(newTime, current.OriginalStartTimeZone);
        try
        {
            // Outlook tells the attendees of an event the user organises; nothing is sent for one without attendees.
            await RetryAsync(
                ct => _graph.PatchAsync(GraphClient.Api($"me/events/{Uri.EscapeDataString(key.ItemId)}?$select=id"), patch, MicrosoftJson.Default.EventTimePatch, MicrosoftJson.Default.EventDto, CalendarPrefer, ct),
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (GraphNotFoundException)
        {
            return new WriteResult(WriteOutcome.NotFound);
        }

        return new WriteResult(WriteOutcome.Applied);
    }

    private static bool IsMovable(EventDto current) =>
        current.Type is { } type
        && (type.Equals("singleInstance", StringComparison.OrdinalIgnoreCase)
            || type.Equals("occurrence", StringComparison.OrdinalIgnoreCase)
            || type.Equals("exception", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The body of a move. A timed event is written in its own zone when that is known (so Outlook keeps showing it there), else in
    /// UTC. An all-day event is written as midnight to midnight in the zone it already has, else UTC.
    /// </summary>
    internal static EventTimePatch Patch(EventTime time, string? eventZoneName)
    {
        switch (time)
        {
            case AllDayEvent a:
                var zone = Zones.Resolve(eventZoneName) is { } z && z.IanaId != "UTC" ? eventZoneName!.Trim() : "UTC";
                return new EventTimePatch
                {
                    IsAllDay = true,
                    Start = new DateTimeZoneDto { DateTime = Midnight(a.Start), TimeZone = zone },
                    End = new DateTimeZoneDto { DateTime = Midnight(a.EndExclusive), TimeZone = zone },
                };
            case TimedEvent t:
                var resolved = Zones.Resolve(t.TimeZoneId) ?? Zones.Resolve(eventZoneName);
                var tz = resolved?.Zone ?? TimeZoneInfo.Utc;
                var name = resolved?.IanaId ?? "UTC";
                return new EventTimePatch
                {
                    IsAllDay = false,
                    Start = new DateTimeZoneDto { DateTime = Wall(t.Start, tz), TimeZone = name },
                    End = new DateTimeZoneDto { DateTime = Wall(t.End, tz), TimeZone = name },
                };
            default:
                throw new ArgumentException("Unknown event time kind.", nameof(time));
        }
    }

    private static string Midnight(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00";

    private static string Wall(DateTimeOffset instant, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(instant, zone).DateTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
}

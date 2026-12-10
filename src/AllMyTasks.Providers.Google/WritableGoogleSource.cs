using System.Globalization;
using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using Microsoft.Extensions.Logging;

namespace AllMyTasks.Providers.Google;

/// <summary>
/// A Google account the user allowed the app to change: events can be moved. Created instead of <see cref="GoogleSource"/> only
/// when the source's <c>allowChanges</c> switch is on, which also asks Google for the broader <c>calendar.events</c> scope.
/// Google Tasks stays read-only.
/// </summary>
internal sealed class WritableGoogleSource(
    string id,
    string displayName,
    GoogleClient client,
    GoogleAuth auth,
    bool tasks,
    ILogger? logger = null,
    TimeProvider? timeProvider = null)
    : GoogleSource(id, displayName, client, auth, calendars: true, tasks, logger, timeProvider, allowChanges: true), IWritableCalendarSource
{
    internal const string MoveFields = "id,etag,status,updated,start,end,recurrence,recurringEventId,attendees(self)";

    public async Task<WriteResult> RescheduleAsync(ItemKey key, EventTime newTime, string? baseVersion, Guid changeId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(newTime);
        if (key.SourceId != Id || key.IsOverride)
        {
            throw new SourceException("The event belongs to another source or is part of a repeating event.");
        }

        var url = GoogleClient.Api(
            GoogleClient.CalendarRoot,
            $"calendars/{Uri.EscapeDataString(key.CollectionId)}/events/{Uri.EscapeDataString(key.ItemId)}",
            ("fields", MoveFields));

        // Read first: the version check, the repeat and attendee rules, and the ETag the write is conditioned on.
        EventDto current;
        try
        {
            current = await RetryAsync(ct => _client.GetAsync(url, GoogleJson.Default.EventDto, ct), cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (GoogleNotFoundException)
        {
            return new WriteResult(WriteOutcome.NotFound);
        }

        if (string.Equals(current.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
        {
            return new WriteResult(WriteOutcome.NotFound);
        }

        if (current.Recurrence is { Count: > 0 } || !string.IsNullOrEmpty(current.RecurringEventId))
        {
            throw new SourceException("This event repeats in Google, so it was not moved from the app.");
        }

        if (baseVersion is not null
            && DateTimeOffset.TryParse(baseVersion, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var seen)
            && Text.ParseInstant(current.Updated) is { } remote
            && remote != seen)
        {
            throw new SourceConflictException("The event was changed in Google after you saw it. Retry to move it anyway, or discard this change.");
        }

        var patch = new EventPatch { Start = TimeDto(newTime, start: true), End = TimeDto(newTime, start: false) };
        var others = current.Attendees?.Any(a => !a.Self) == true;
        var patchUrl = GoogleClient.Api(
            GoogleClient.CalendarRoot,
            $"calendars/{Uri.EscapeDataString(key.CollectionId)}/events/{Uri.EscapeDataString(key.ItemId)}",
            ("fields", MoveFields),
            ("sendUpdates", others ? "all" : "none"));
        try
        {
            await RetryAsync(
                ct => _client.PatchAsync(patchUrl, patch, GoogleJson.Default.EventPatch, GoogleJson.Default.EventDto, current.Etag, ct),
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (GoogleNotFoundException)
        {
            return new WriteResult(WriteOutcome.NotFound);
        }

        return new WriteResult(WriteOutcome.Applied);
    }

    private static EventTimeDto TimeDto(EventTime time, bool start) => time switch
    {
        AllDayEvent a => new EventTimeDto { Date = (start ? a.Start : a.EndExclusive).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
        TimedEvent t => new EventTimeDto
        {
            DateTime = (start ? t.Start : t.End).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
            TimeZone = t.TimeZoneId is { } zone && Zones.Find(zone) is not null ? zone : null,
        },
        _ => throw new ArgumentException("Unknown event time kind.", nameof(time)),
    };
}

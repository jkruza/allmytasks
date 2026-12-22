using System.Globalization;
using System.Text.Json.Serialization.Metadata;
using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using AllMyTasks.Core.Tasks;
using Microsoft.Extensions.Logging;

namespace AllMyTasks.Providers.Google;

/// <summary>
/// A Google account the user allowed the app to change. Created instead of <see cref="GoogleSource"/> when either switch is on:
/// <c>allowChanges</c> (events can be moved; asks Google for the broader <c>calendar.events</c> scope) or <c>allowTaskChanges</c>
/// (tasks can be completed, reopened and re-dated; asks for the <c>tasks</c> scope). A kind whose switch is off has only read-only
/// collections, so the app never offers it a change, and the methods refuse it as well.
/// </summary>
internal sealed class WritableGoogleSource(
    string id,
    string displayName,
    GoogleClient client,
    GoogleAuth auth,
    bool calendars,
    bool tasks,
    bool calendarChanges,
    bool taskChanges,
    ILogger? logger = null,
    TimeProvider? timeProvider = null)
    : GoogleSource(id, displayName, client, auth, calendars, tasks, logger, timeProvider, calendarChanges, taskChanges), IWritableCalendarSource, IWritableTaskSource
{
    private readonly bool _calendarChanges = calendarChanges;
    private readonly bool _taskChanges = taskChanges;

    internal const string PatchedTaskFields = "id,status,due,updated";

    internal const string MoveFields = "id,etag,status,updated,start,end,recurrence,recurringEventId,originalStartTime,attendees(self)";

    public async Task<WriteResult> RescheduleAsync(ItemKey key, EventTime newTime, string? baseVersion, Guid changeId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(newTime);
        if (!_calendarChanges)
        {
            throw new SourceException("Changes to Google Calendar are not allowed for this source.");
        }

        if (key.SourceId != Id)
        {
            throw new SourceException("The event belongs to another source.");
        }

        // Read first: the version check, the repeat and attendee rules, and the ETag the write is conditioned on. One occurrence of
        // a series is its own event in Google (an "instance"), found by its original start; changing it makes it an exception.
        EventDto? current;
        try
        {
            current = key.IsOverride
                ? await FindInstanceAsync(key, cancellationToken).ConfigureAwait(false)
                : await RetryAsync(ct => _client.GetAsync(EventUrl(key.CollectionId, key.ItemId), GoogleJson.Default.EventDto, ct), cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (GoogleNotFoundException)
        {
            return new WriteResult(WriteOutcome.NotFound);
        }

        if (current is null || string.Equals(current.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
        {
            return new WriteResult(WriteOutcome.NotFound);
        }

        // Only a single event or one occurrence is moved; the series itself (its first event, which carries the rule) is not.
        if (current.Recurrence is { Count: > 0 } || (!key.IsOverride && !string.IsNullOrEmpty(current.RecurringEventId)))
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
            $"calendars/{Uri.EscapeDataString(key.CollectionId)}/events/{Uri.EscapeDataString(current.Id ?? key.ItemId)}",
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

    private static Uri EventUrl(string calendarId, string eventId) =>
        GoogleClient.Api(
            GoogleClient.CalendarRoot,
            $"calendars/{Uri.EscapeDataString(calendarId)}/events/{Uri.EscapeDataString(eventId)}",
            ("fields", MoveFields));

    /// <summary>
    /// The one occurrence of a series that started at <see cref="ItemKey.RecurrenceId"/> before any change (the <c>originalStart</c> of
    /// Google's instances list), or null when the series has no such occurrence. An all-day occurrence is looked for as a day
    /// when the date-time form finds nothing.
    /// </summary>
    private async Task<EventDto?> FindInstanceAsync(ItemKey key, CancellationToken cancellationToken)
    {
        var original = key.RecurrenceId!.Value.ToUniversalTime();
        var forms = new List<string> { original.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) };
        if (original.TimeOfDay == TimeSpan.Zero)
        {
            forms.Add(original.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        foreach (var form in forms)
        {
            var url = GoogleClient.Api(
                GoogleClient.CalendarRoot,
                $"calendars/{Uri.EscapeDataString(key.CollectionId)}/events/{Uri.EscapeDataString(key.ItemId)}/instances",
                ("originalStart", form),
                ("showDeleted", "false"),
                ("maxResults", "5"),
                ("fields", "items(" + MoveFields + ")"));
            var page = await RetryAsync(ct => _client.GetAsync(url, GoogleJson.Default.ListPageEventDto, ct), cancellationToken: cancellationToken).ConfigureAwait(false);
            if (page.Items?.FirstOrDefault() is { } found)
            {
                return found;
            }
        }

        return null;
    }

    public Task<WriteResult> CompleteAsync(ItemKey key, Guid changeId, CancellationToken cancellationToken = default) =>
        PatchTaskAsync(key, GoogleJson.Default.TaskCompletePatch, new TaskCompletePatch { Status = "completed" }, cancellationToken);

    public Task<WriteResult> ReopenAsync(ItemKey key, Guid changeId, CancellationToken cancellationToken = default) =>
        PatchTaskAsync(key, GoogleJson.Default.TaskReopenPatch, new TaskReopenPatch { Status = "needsAction" }, cancellationToken);

    public Task<WriteResult> SetDueAsync(ItemKey key, TaskDue? due, Guid changeId, CancellationToken cancellationToken = default) =>
        PatchTaskAsync(key, GoogleJson.Default.TaskDuePatch, new TaskDuePatch { Due = DueText(due) }, cancellationToken);

    /// <summary>Google's text for a due value: a day as midnight UTC (Google keeps no time of day). A due with a time keeps its own day.</summary>
    internal static string? DueText(TaskDue? due) => due switch
    {
        null => null,
        DueDate d => Midnight(d.Date),
        DueDateTime t => Midnight(DateOnly.FromDateTime(t.At.DateTime)),
        _ => throw new ArgumentException("Unknown due kind.", nameof(due)),
    };

    private static string Midnight(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00.000Z";

    private async Task<WriteResult> PatchTaskAsync<TBody>(ItemKey key, JsonTypeInfo<TBody> bodyInfo, TBody body, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (!_taskChanges)
        {
            throw new SourceException("Changes to Google Tasks are not allowed for this source.");
        }

        if (key.SourceId != Id)
        {
            throw new SourceException("The task belongs to another source.");
        }

        var url = GoogleClient.Api(
            GoogleClient.TasksRoot,
            $"lists/{Uri.EscapeDataString(key.CollectionId)}/tasks/{Uri.EscapeDataString(key.ItemId)}",
            ("fields", PatchedTaskFields));
        try
        {
            await RetryAsync(
                ct => _client.PatchAsync(url, body, bodyInfo, GoogleJson.Default.TaskDto, null, ct),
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

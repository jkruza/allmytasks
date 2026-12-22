using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Changes;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using Microsoft.Extensions.Logging;
using static AllMyTasks.Providers.ICal.CalDav.DavXml;

namespace AllMyTasks.Providers.ICal.CalDav;

/// <summary>
/// A CalDAV account the user allowed the app to change (<c>allowChanges</c>): single events, and one occurrence of a repeating event, on calendars the server says the user may
/// write to can be moved. The event's own resource is read, only its start and end are rewritten, and it is sent back with
/// <c>If-Match</c> so a change made on the server in between is never overwritten.
/// </summary>
internal sealed class WritableCalDavSource(
    string id,
    string displayName,
    Uri baseUrl,
    CalDavClient client,
    TimeZoneInfo displayZone,
    ILogger? logger = null,
    TimeProvider? timeProvider = null)
    : CalDavSource(id, displayName, baseUrl, client, logger, timeProvider, allowChanges: true), IWritableCalendarSource
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    public async Task<WriteResult> RescheduleAsync(ItemKey key, EventTime newTime, string? baseVersion, Guid changeId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(newTime);
        if (key.SourceId != Id)
        {
            throw new SourceException("The event belongs to another source.");
        }

        var calendar = await FindCalendarAsync(key.CollectionId, cancellationToken).ConfigureAwait(false);
        if (calendar is null)
        {
            return new WriteResult(WriteOutcome.NotFound);
        }

        if (!calendar.CanWrite)
        {
            throw new SourceException("The server does not let you change events in this calendar.");
        }

        var collectionUrl = new Uri(_baseUrl, calendar.Href);

        // Read first: the version check, the rules, and the resource's entity tag for If-Match.
        var found = await RetryAsync(ct => FindResourceAsync(collectionUrl, key.ItemId, ct), cancellationToken: cancellationToken).ConfigureAwait(false);
        if (found is null)
        {
            return new WriteResult(WriteOutcome.NotFound);
        }

        var edit = IcsEditor.Move(found.Data, key.ItemId, newTime, _time.GetUtcNow(), key.RecurrenceId, displayZone);
        if (edit is null)
        {
            return new WriteResult(WriteOutcome.NotFound);
        }

        if (baseVersion is not null
            && DateTimeOffset.TryParse(baseVersion, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var seen)
            && edit.LastModified is { } remote
            && remote != seen)
        {
            throw new SourceConflictException("The event was changed on the server after you saw it. Retry to move it anyway, or discard this change.");
        }

        if (!edit.Changed)
        {
            return new WriteResult(WriteOutcome.AlreadyInState);
        }

        var reply = await _client.PutAsync(found.Url, edit.Text, found.ETag, cancellationToken).ConfigureAwait(false);
        return reply.Status switch
        {
            200 or 201 or 204 => new WriteResult(WriteOutcome.Applied),
            404 or 410 => new WriteResult(WriteOutcome.NotFound),
            412 => throw new SourceConflictException("The event was changed on the server after you saw it. Retry to move it anyway, or discard this change."),
            403 => throw new SourceException("The server does not let you change this event."),
            _ => throw new SourceException($"The server refused the change (HTTP {reply.Status})."),
        };
    }

    private sealed record FoundResource(Uri Url, string? ETag, string Data);

    /// <summary>The resource holding the event with this UID: by a UID query, else by reading the calendar's events.</summary>
    private async Task<FoundResource?> FindResourceAsync(Uri collectionUrl, string uid, CancellationToken cancellationToken)
    {
        foreach (var body in new[] { CalendarQueryByUidBody(uid), CalendarQueryBody() })
        {
            var reply = await _client.ReportAsync(collectionUrl, body, cancellationToken).ConfigureAwait(false);
            if (reply.Status == 404)
            {
                return null;
            }

            if (reply.Status is not (207 or 200))
            {
                continue;
            }

            foreach (var response in ParseMultistatus(reply.Body).Responses.Where(r => !r.IsGone))
            {
                var data = response.Text(C + "calendar-data");
                if (!string.IsNullOrWhiteSpace(data) && IcsEditor.Probe(data, uid).Found)
                {
                    // The server's href is only used as a path on the configured host, so a reply can never aim the password elsewhere.
                    var etag = response.Text(D + "getetag");
                    return new FoundResource(new Uri(_baseUrl, PathOf(collectionUrl, response.Href)), string.IsNullOrWhiteSpace(etag) ? null : etag.Trim(), data);
                }
            }
        }

        return null;
    }
}

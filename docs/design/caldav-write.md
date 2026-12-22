# CalDAV write support: moving events

Sixth slice of [write support](write-support.md), tracked in [#187](https://github.com/jkruza/allmytasks/issues/187)
(part of [#75](https://github.com/jkruza/allmytasks/issues/75)); order and scope agreed by Jarek on #75 (2026-12-20).
**Status: built as an opt-in preview; not yet tried on a live CalDAV server.** The provider itself is described in
[ical-caldav-provider.md](ical-caldav-provider.md); this slice mirrors the event moves for Google Calendar and Outlook
([write-support.md](write-support.md), [outlook-write.md](outlook-write.md)).

## What it does

One action on events of a **CalDAV** source: **move a single event** to another day or time, keeping its length. Nothing else
about the event changes: the title, notes, location, alarms, unknown properties and the way the file is folded are sent back as the
server sent them.

Not offered:

- **The whole series.** Moving one occurrence is supported ([repeating-events-write.md](repeating-events-write.md)): an exception
  (`RECURRENCE-ID`) is added or changed. The series' own event, all events, "this and all following" (`RANGE=THISANDFUTURE`) are not
  moved; a single-event move of a series fails with "repeats on the server".
- **Events with attendees.** A CalDAV client does not know which of the addresses on the event is the user, and a scheduling
  server may tell the attendees about the change, so the app does not move these at all (unlike Google and Outlook, where the
  organiser can).
- **Plain `.ics` feeds** (kind `ical`): they are a read-only download, never written.
- Creating, editing or deleting events, tasks (`VTODO`) and answering invitations.

## How it works

- **Opt-in, own switch.** Per-source `allowChanges`, "Allow All My Tasks to move events (preview)", off by default. Off, the
  source is exactly as before: every calendar read-only and no write code reachable (the source is not even an
  `IWritableCalendarSource`).
- **Writable calendars.** With the switch on, discovery also asks for `current-user-privilege-set` (RFC 3744). A calendar is
  writable when the server lists `write`, `write-content` or `all`. A server that does not report privileges leaves its
  calendars read-only, which is the safe reading.
- **Rules before a write** (the app checks them first, the provider checks again on the file it reads): a single event (no `RRULE`,
  `RDATE`, `EXDATE`, `RECURRENCE-ID`, and no second event with the same `UID`), or one occurrence of a series, not `STATUS:CANCELLED`, no `ATTENDEE`, and the same
  kind as shown (a date event stays a date event).
- **Same write path as the other providers:** local first through the pending-changes queue; shown at once, kept across restarts,
  delivered on the next sync, shown as failed if the server refuses it; Retry, Discard and one level of Undo.

## What goes on the wire

1. Find the event's resource: `REPORT calendar-query` on the calendar with a `prop-filter` on `UID`; a server that ignores or
   rejects the filter is asked for the calendar's events and the one with the `UID` is picked. The `href` the server returns is
   only used as a path on the configured host, so a reply can never send the password to another host.
2. Edit the text of that one resource (the app's id for an event is its `UID`):
   - `DTSTART` and, if the event has one, `DTEND` are replaced; a `DURATION` stays as it is.
   - `LAST-MODIFIED` is set to now (added if missing) and `SEQUENCE` goes up by one (added as 1 if missing).
   - Everything else is untouched.
3. `PUT` the whole resource back with `If-Match: <the entity tag read in step 1>`.

| Event as it was | New `DTSTART` / `DTEND` |
| --- | --- |
| UTC (`...Z`) | UTC |
| `TZID` the app knows | the same `TZID` text, wall clock of that zone |
| no zone (floating) | floating, the wall clock chosen |
| `TZID` the app cannot resolve | UTC (every server and client reads it) |
| all day | `;VALUE=DATE:` dates |

- **Conflicts.** The version the user saw is the event's `LAST-MODIFIED`. If the file has a different one when the change is
  delivered, nothing is written and the change fails with a conflict ("changed on the server after you saw it"); Retry moves it
  anyway, Discard drops it. `If-Match` then makes the write itself atomic: a `412` (the resource changed between the read and the
  `PUT`) is the same conflict. A server that gives no entity tag gets the `PUT` without `If-Match`.
- **Replies.** `200`, `201` and `204` are done. `404` and `410` are "not found", like a vanished task. `403` fails **that change**
  with a plain message and leaves the source working. Any other refusal fails the change with its status number only. `401`,
  `429` and `5xx` behave as for reads. The write is not retried automatically: after a lost answer a retry would meet its own
  new entity tag and report a conflict that is not one.
- **Already there.** If the event already has the requested time, nothing is sent and the change counts as done.
- **Security as for reads.** Credentials only go over https (unless the source allows http), only to the configured host, a
  redirect to another host is refused, and no message or diagnostic includes the password, an address or the server's reply body.

## Not in this slice

Moving a whole series, events with attendees, tasks (`VTODO`), creating, editing and
deleting events, answering invitations, moving an event to another calendar.

## Unverified

Built from the CalDAV and iCalendar standards and a fake server only. To check on a live server (Nextcloud, Radicale, iCloud,
Fastmail, Baikal ...):

- That the server reports `current-user-privilege-set` on calendar collections, and which servers do not (their calendars then
  stay read-only).
- That the `prop-filter` on `UID` finds the event, or that the fall-back to listing the calendar is fast enough.
- That the `PUT` with `If-Match` replaces the resource, that the server accepts the edited file (especially `SEQUENCE` and
  `LAST-MODIFIED`) and that the next sync shows the new time.
- That an event with a `TZID` whose definition (`VTIMEZONE`) is in the file still shows in its zone after the move.
- What the server answers for a calendar the user may see but not change (the app assumes 403).

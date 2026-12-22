# Write support for repeating events: moving one occurrence

Seventh slice of [write support](write-support.md), tracked in [#189](https://github.com/jkruza/allmytasks/issues/189)
(part of [#75](https://github.com/jkruza/allmytasks/issues/75)). Jarek gave the green light for repeating events on #75 on
2026-12-22, after every provider slice had merged. **Status: built as part of the existing opt-in previews; not yet tried on a
live account.**

## Decision: this slice moves one occurrence

A repeating event can be changed at three scopes: **this event only**, **all events** and **this and all following**. This
slice builds only the first, for the three calendar providers that can move events (Google Calendar, Outlook, CalDAV):

- It is what a person means by dragging one entry in a calendar, and it is the only scope that never changes what the series
  means. The series, its rule and every other occurrence stay exactly as they were.
- On the server the occurrence becomes an *exception* (Google: an instance with its own start; Outlook: an exception;
  CalDAV: a second `VEVENT` with a `RECURRENCE-ID`), exactly as when the provider's own app moves one occurrence.
- **All events** and **this and all following** need decisions that are not about plumbing: what happens to a rule such as
  `BYDAY=MO` when the first event moves to a Tuesday, what happens to earlier exceptions, and (for "following") splitting the
  series into two, which every provider does differently. They are **not built**. If wanted, they are separate slices and
  need Jarek's call on those semantics first.

## What the user sees

Nothing new to learn: in the details pane of an occurrence of a repeating event the same date picker, start time and Move
appear (when the calendar allows changes), with the note "Only this one is moved; the other events in the series stay as they
are." Undo moves the occurrence back to where the series had it (which leaves an exception equal to the original). Not
offered, with the reason shown: cancelled events and events with other attendees where the user is not the organiser (CalDAV:
any attendees, see [caldav-write.md](caldav-write.md)).

## How it works

- **Key.** A generated occurrence of a series is queued under the series' key with `ItemKey.RecurrenceId` set to the occurrence's
  original start (midnight UTC for an all-day one): `EventReschedule.KeyOf`. An occurrence that already is an exception keeps its
  own key. A series' own key (no `RecurrenceId`) is never queued by the UI; a provider refuses it ("the whole series").
- **Queue.** The pending-changes queue remembers the `RecurrenceId` (new table `pending_change_occurrence`, migration 008), so
  the move survives a restart. A newer move of the same occurrence replaces the older unsent one.
- **Shown at once.** `PendingOverlay` shows a queued move of an occurrence the cache has no exception for as that exception
  (a copy of the series' event without its rule, at the new time); an existing exception just gets the new time. The cache itself is
  untouched until the next sync brings the real exception.
- **Version check.** The version the user saw is the `LastModified` of the event shown: the exception's, or the series'
  for a generated occurrence. A provider that sees a different one fails the change as a conflict (Retry moves it anyway). Moving
  one occurrence can change the series' own timestamp on some servers, so a second move of another occurrence before the next
  sync may report a conflict that Retry resolves.

### Per provider

| Provider | Finding the occurrence | Writing |
| --- | --- | --- |
| Google Calendar | `events/{series}/instances?originalStart=...` (as a date-time; as a date for an all-day occurrence when that finds nothing) | `PATCH` of the instance's `start` and `end` with its ETag as `If-Match`; `sendUpdates=all` when others attend |
| Outlook | Outlook already stores every occurrence as its own event with its own id; nothing to find | The same `PATCH` as for a single event (`occurrence` and `exception` types are accepted; the `seriesMaster` is refused) |
| CalDAV | The resource with the series' `UID`; an existing exception is matched by its `RECURRENCE-ID` | If there is no exception yet, a second `VEVENT` is added to the resource: a copy of the series' event without `RRULE`/`RDATE`/`EXDATE`/`DURATION`, with `RECURRENCE-ID` (in the series' own date, `TZID` or UTC form) and the new `DTSTART`/`DTEND`. An existing exception is changed in place. The resource is `PUT` back with `If-Match` |

Refused with a plain message: the series itself, an exception with `RANGE=THISANDFUTURE` (CalDAV), a cancelled occurrence, and
attendee events as above. A move to the time the series already has changes nothing and counts as done (CalDAV).

## Not in this slice

Moving all events, "this and all following", changing or ending the repeat rule, cancelling or deleting one occurrence, repeating
*tasks* (Todoist and Google Tasks repeating tasks stay as before: not re-dated from the app), adding or removing attendees.

## Unverified

Built from the providers' documentation and fakes only. To check on live accounts:

- **Google:** that `instances` accepts `originalStart` in both forms and returns the one instance; that `PATCH` of an instance
  with only `start` and `end` makes it an exception that the next sync returns with `recurringEventId` and `originalStartTime`.
- **Outlook:** that `PATCH` of an `occurrence` id moves just that occurrence and the next `calendarView/delta` shows it as an
  `exception`, and what happens to occurrences when the series changed since the last sync (the id may no longer exist).
- **CalDAV:** that servers accept the added `VEVENT` (Nextcloud, Radicale, iCloud, Fastmail ...), that a series with a `VTIMEZONE`
  keeps showing in its zone, and what the server does with `SEQUENCE` of an exception.
- **App:** that the moved occurrence shows at once in the month, week and upcoming views and that Undo behaves as described.

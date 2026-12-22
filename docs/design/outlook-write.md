# Outlook write support: moving events

Fifth slice of [write support](write-support.md), tracked in [#184](https://github.com/jkruza/allmytasks/issues/184)
(part of [#75](https://github.com/jkruza/allmytasks/issues/75)); order and scope agreed by Jarek on #75 (2026-12-20).
**Status: built as an opt-in preview; not yet tried on a live Outlook.com account.** The provider itself is described in
[outlook-calendar-provider.md](outlook-calendar-provider.md); this slice mirrors the Google Calendar move in
[write-support.md](write-support.md).

## What it does

One action on Outlook **calendar events**: **move a single event** to another day or time, keeping its length. Nothing
else about the event changes (title, notes, attendees, location and so on are never sent).

Not offered:

- **Microsoft To Do.** It is being discontinued, so tasks stay read-only whatever the switch says.
- **The whole series.** Moving one occurrence or exception is supported ([repeating-events-write.md](repeating-events-write.md));
  the series master, all events and "this and all following" are not and fail with "the whole repeating series".
- Creating, editing or deleting events, and answering invitations.

## How it works

- **Opt-in, own switch.** Per-source `allowChanges`, "Allow All My Tasks to move events in Outlook calendar (preview)", off by
  default. Off, the source is exactly as before: `Calendars.Read` only, every calendar read-only, no write code reachable.
- **Permission.** On, the source asks for **`Calendars.ReadWrite`** instead of `Calendars.Read`. A sign-in saved before
  (read-only) does not cover it, so the first sync afterwards deletes the saved refresh token and opens the browser once,
  as Google does. The granted scopes are remembered in the secret store (`granted-scopes`); a sign-in saved before that
  existed counts as read-only. Turning the switch off again keeps the broader sign-in, which still covers reading.
- **Writable calendars.** With the switch on, a calendar is writable when Graph says `canEdit` is true (not for subscribed
  or holiday calendars). Others stay read-only.
- **Rules before a write** (the app checks them first; the provider checks again): not the series master, not cancelled, and an event
  with other attendees only when the user is the organiser (everyone is told).
- **Same write path as the other providers:** local first through the pending-changes queue; shown at once, kept across
  restarts, delivered on the next sync, shown as failed if Outlook refuses it; Retry, Discard and one level of Undo.

## Graph's API

Read, then change, the event by id (`IdType="ImmutableId"` is already sent, so ids stay valid when an event moves between
folders):

1. `GET /me/events/{id}?$select=id,type,seriesMasterId,isCancelled,isOrganizer,isAllDay,lastModifiedDateTime,originalStartTimeZone,start,end,attendees`
2. `PATCH /me/events/{id}` with only `start`, `end` and `isAllDay`.

| Event | Body |
| --- | --- |
| Timed | `{"start":{"dateTime":"2026-11-03T14:00:00","timeZone":"Europe/Warsaw"},"end":{...},"isAllDay":false}` |
| All day | `{"start":{"dateTime":"2026-11-03T00:00:00","timeZone":"W. Europe Standard Time"},"end":{...},"isAllDay":true}` |

- **Zone.** A timed event is written in its own zone when the app knows it (an IANA name), else in UTC, so Outlook keeps
  showing the event in the zone it had. An all-day event is written as midnight to midnight in the zone the event already
  has (as Graph reported it), else UTC.
- **Conflicts.** The version the user saw is the event's `lastModifiedDateTime`. If the event has a different one when the
  change is delivered, the change fails with a conflict ("changed in Outlook after you saw it"); Retry moves it anyway,
  Discard drops it. There is **no atomic condition** on the write (Graph's `If-Match` on events is not relied on), so a change
  made between the read and the `PATCH` can be overwritten; the window is a fraction of a second.
- **Attendees.** Outlook itself sends the update to the attendees of an event the user organises. The app does not choose
  whether to notify.
- **Replies.** `404` (or a cancelled event) is "not found", like a vanished task. `403` fails **that change** with a plain
  message and leaves the source working (it is not treated as a rejected sign-in, unlike on reads). `401`, `429` and `5xx`
  behave as for reads.
- **Security as for reads.** The token only goes to `graph.microsoft.com` over https, redirects are not followed, requests
  time out, and no message or diagnostic includes the token, an address or Graph's reply body (which can hold event text).

## Not in this slice

Microsoft To Do (discontinued), moving a whole series, work and school accounts, creating, editing or deleting events, answering
invitations, CalDAV (the next slice), shared calendars.

## Unverified

Built from Graph's documentation and fakes only. To check on a live Outlook.com account:

- That the first sync after switching on asks for the new permission once and then works, and that the app's Entra
  registration lists `Calendars.ReadWrite` (see [oauth-setup.md](../oauth-setup.md)).
- That the `PATCH` with `start`, `end` and `isAllDay` moves a timed event and an all-day event, and that an **IANA zone name**
  and a Windows zone name are both accepted in `timeZone`.
- That an event moved this way keeps its zone in Outlook, and that a `canEdit` calendar other than the default one works.
- That attendees of an organised event get the update, and what Graph answers when the user is not the organiser (the app
  assumes it never gets that far).
- What Graph answers for an event the user may see but not edit (the app assumes 403).

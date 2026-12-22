# Write support (partly built)

Tracked in [#75](https://github.com/jkruza/allmytasks/issues/75). **Status: built as an opt-in preview for three
actions on seven providers: Todoist and Google Tasks (complete, reopen, change or clear the due date), Google Calendar, Outlook and CalDAV
(move an event), and Jira and GitLab (due dates only). The other providers are still a plan.** Google Tasks is the second slice
([google-tasks-write.md](google-tasks-write.md), [#172](https://github.com/jkruza/allmytasks/issues/172)); Jira due dates the third
([jira-write.md](jira-write.md), [#179](https://github.com/jkruza/allmytasks/issues/179)); GitLab issue due dates the fourth
([gitlab-write.md](gitlab-write.md), [#181](https://github.com/jkruza/allmytasks/issues/181)); moving Outlook events the fifth
([outlook-write.md](outlook-write.md), [#184](https://github.com/jkruza/allmytasks/issues/184)); moving CalDAV events the sixth
([caldav-write.md](caldav-write.md), [#187](https://github.com/jkruza/allmytasks/issues/187)); moving one occurrence of a repeating
event the seventh ([repeating-events-write.md](repeating-events-write.md), [#189](https://github.com/jkruza/allmytasks/issues/189)). See [First slice](#first-slice-built) for what exists and
[Unverified](#unverified) for what has not been tried on a live account.

The app is a read-only overview ([product-scope.md](product-scope.md)). Write support adds a small, careful set of
writes so that the things you do right after looking at the overview can be done without leaving it.

## First slice (built)

Decided 2026-12-10 on #75: the first slice covers **one task provider and one calendar**, Todoist and Google Calendar.

| Action | Todoist | Google Calendar |
| --- | --- | --- |
| Complete, reopen | Built earlier ([complete-tasks.md](complete-tasks.md)) | n/a |
| Change or clear the due date | **Built** | n/a |
| Move an event | n/a | **Built** |

Everything below the "Rules" heading holds for these. What this slice adds to the earlier completion work:

- **Interfaces.** `IWritableTaskSource` gains `SetDueAsync(key, due, changeId)`; the new `IWritableCalendarSource` has
  `RescheduleAsync(key, newTime, baseVersion, changeId)`. A source that does not implement them is read-only.
- **Pending changes.** `PendingKind` gains `SetDue` and `Reschedule`. A change carries a `Payload` (the new due value or
  the new event time, as text from `ChangePayload`) and a `BaseVersion` (the version of the event the user saw).
  Stored in a new table `pending_change_data` (migration 007), so complete and reopen rows are unchanged.
  A newer due or move for the same item **replaces** the older one that was not sent yet and keeps the first
  `BaseVersion`. It does not cancel a queued completion; both are sent, oldest first.
- **Overlay.** The views show a pending due date on the task and a pending move on the event (the cache is untouched).
  An event moved into a day that was not in the queried range shows there only after the next sync.
- **Due dates.** The details pane has a date picker with Set date and Clear date. A date-only due stays date-only; a due
  with a time keeps its time of day in the display zone. **Repeating tasks cannot be re-dated from the app**: Todoist
  would need the recurrence text rewritten, which this feature never does (see the table below). Completed tasks are not
  offered it either.
- **Moving events.** The details pane has a date picker, a start time (not for all-day events) and Move. The length is
  kept; all-day events keep their number of days. Not offered, with the reason shown in the pane:
  cancelled events, and events with other attendees where you are not the organiser. A repeating event moves **one occurrence**
  at a time ([repeating-events-write.md](repeating-events-write.md)); the series itself is never changed. If you are the organiser of an event with attendees, the pane says moving it sends an update to them, and the
  app asks Google to do so (`sendUpdates=all`); a solo event sends nothing.
- **Conflicts.** Before a move the provider reads the event and compares its `updated` time with the version the user saw.
  A different one is a `SourceConflictException`: nothing is sent, the change shows as failed ("changed after you saw
  it"), the remote value stays. **Retry** drops the version, so the user's value is sent anyway; Discard gives up. The
  write itself is conditioned on the event's ETag (`If-Match`), so a change that lands between the read and the write is a
  conflict too (HTTP 412). Todoist has no version tag: its due change always overwrites.
- **Undo.** One level, as proposed: after a due change or a move, the notice bar offers Undo for eight seconds. It queues
  the old value (a move back is sent without a version check, because the source was last changed by this app).
  Completing a repeating task still has no Undo.
- **Opt-in and scopes.** Todoist: the existing `allowChanges` switch. Google: a new `allowChanges` switch, **off by
  default**, labelled "(preview)". Switching it on makes the source ask for `calendar.events` instead of
  `calendar.events.readonly` (it includes read access); the app records which scopes the saved sign-in was granted, and when
  the source needs more than that it drops the saved refresh token and asks once for a new sign-in in the browser.
  Switching it off again keeps working with the wider sign-in. Google Tasks has its own switch (second slice). Only calendars where the
  account is owner or writer are writable.
  **The project's Google OAuth client must have `calendar.events` on its consent screen** (docs/oauth-setup.md).
- **Not in this slice:** completion and dates for Microsoft To Do (not planned, it is being discontinued)
  `PUT`, moving a whole series, creating, editing or deleting anything.

## Scope of writes

Exactly three actions, nothing more:

1. **Complete and reopen a task.**
2. **Change a task's date** (due date, or clear it).
3. **Reschedule an event** (move its start and end; keep its duration unless told otherwise).

Not planned: creating items, editing titles or notes, moving between lists, deleting, accepting or declining
invitations, changing attendees. If one of these is wanted later it needs its own design.

## Rules that apply to every write

- **Opt-in per source**, off by default, with a clear statement of what the source's token or scope will then
  be allowed to do. Existing read-only sources stay read-only until the user switches this on.
- **Minimal scopes**, requested only when the user opts in (for Google and Microsoft, by incremental authorisation).
- **Local first, then delivered**: the change shows at once, is stored in the pending-changes queue defined in
  [complete-tasks.md](complete-tasks.md), survives a restart, and is shown as failed if it cannot be delivered.
  Nothing is dropped silently.
- **Conflicts**: the provider's version tag (ETag, `updated`, sync token) is sent where the API supports it. A
  conflict is shown to the user and the remote value wins unless they retry. No merging.
- **Interfaces**: the capability interfaces already reserved in [providers.md](providers.md#write-support-later).
  `IWritableTaskSource` gains `SetDueAsync`; a new `IWritableCalendarSource` has only `RescheduleAsync`. A source
  that does not implement them is simply read-only.

## Per provider

| Provider | Complete | Change date | Reschedule event | Notes |
| --- | --- | --- | --- | --- |
| Todoist | Built (preview) | Built (preview); not for recurring tasks, whose recurrence text is never rewritten | n/a | |
| Google Calendar | n/a | n/a | Built (preview) for single events and one occurrence of a series | `calendar.events` scope, asked for only when the source's switch is on |
| Google Tasks | Built (preview) | Built (preview); day only | n/a | `tasks` scope, asked for only when the source's own switch is on; see [google-tasks-write.md](google-tasks-write.md) |
| Outlook | n/a | n/a | Built (preview) for single events and one occurrence of a series | `Calendars.ReadWrite`, asked for only when the source's switch is on; only events the user organises can be moved if they have attendees; see [outlook-write.md](outlook-write.md) |
| Microsoft To Do | Not planned | Not planned | n/a | Being discontinued; stays read-only |
| Jira | Not offered (a workflow transition) | Built (preview); day only | n/a | API token, no new scope; own switch; see [jira-write.md](jira-write.md) |
| GitLab | Not offered (closing is a workflow decision) | Built (preview) for issues, day only; merge requests have none | n/a | Token needs the `api` scope (not `read_api`); own switch; see [gitlab-write.md](gitlab-write.md) |
| GitHub | Open question | None (GitHub has no due dates) | n/a | "Complete" would mean closing an issue, which is a workflow decision, so these start read-only and need their own proposal |
| iCalendar feed | n/a (feeds are read-only) | n/a | n/a | |
| CalDAV | n/a | n/a | Built (preview) for single events and one occurrence of a series, without attendees | `PUT` with `If-Match`; calendars writable only when the server reports a write privilege; VTODO is not read yet; see [caldav-write.md](caldav-write.md) |

## Todoist completion today

Completing and reopening Todoist tasks ([#54](https://github.com/jkruza/allmytasks/issues/54),
[complete-tasks.md](complete-tasks.md)) was built before the refocus on a read-only overview. Decision:

- **Keep it**, not delete it. It is the first real use of the write path and the pending-changes queue that
  every write needs, and it is opt-in and off by default.
- **Present it as a preview of write support**, not a finished feature. README, site and `complete-tasks.md` say so.
  the first release documentation describes the app as read-only unless a source's "Allow changes" is switched on.
- **No extension for now**: no completion for other providers and no new write actions until write support starts.

Decided 2026-11-01: the option is labelled "(preview)" in the app, and its help text says it previews write support.

## More services

Planned work also includes more services, still to be chosen. Candidates raised so far, only as input to that decision:
Microsoft work and school accounts (already deferred), Linear, Asana, Trello, Notion, Apple Reminders, TickTick,
Azure DevOps, Bitbucket, Basecamp. Choose by user demand and by whether the API has a usable delta feed and a
sign-in the app can handle without a project-owned secret.

## Unverified

Built from the providers' documentation and fakes, **not yet tried on a live account**. To check before this is called
verified:

- Todoist `item_update` with `due: {"date": ...}` for a date and for a UTC time, `due: null` to clear, and what the next
  sync returns (the task's `due.string` and timezone fields afterwards).
- Google `events.patch` of start and end: a timed event across a clock change, an all-day event, `sendUpdates=all` for an
  organiser, the `If-Match` ETag round trip, and the 403 reason when the saved sign-in has no write scope.
- The incremental sign-in: switching the Google switch on for an existing source opens the browser once and works after.
- Repeating events (seventh slice): see the list in [repeating-events-write.md](repeating-events-write.md#unverified): Google `instances?originalStart`, Outlook occurrence ids, CalDAV exceptions.
- CalDAV (sixth slice): see the list in [caldav-write.md](caldav-write.md#unverified): privilege reporting, the UID filter, `PUT` with `If-Match` and the edited file.
- Outlook (fifth slice): see the list in [outlook-write.md](outlook-write.md#unverified): IANA zone names in the `PATCH`, the one-time new sign-in, the `Calendars.ReadWrite` registration.
- GitLab (fourth slice): see the list in [gitlab-write.md](gitlab-write.md#unverified): clearing with an empty `due_date`, the 403 for a `read_api` token.
- Jira (third slice): see the list in [jira-write.md](jira-write.md#unverified): `duedate` PUT and null, what the 400 and 403 look like.
- Google Tasks (second slice): `tasks.patch` with `status` for complete and reopen (`completed: null` on reopen), `due` as midnight UTC, `due: null` to clear, and what the next sync returns; the 403 when the saved sign-in is read-only; tasks that Google Docs or Chat assigned.
- That Google lets an event be moved while its `updated` time seen by the app is the one from the last sync (the version
  check compares exactly).

## Decisions

Decided 2026-12-10 (Jarek, on #75): first slice is Todoist plus Google Calendar; the other proposals below were accepted.

- A reschedule is allowed on events with attendees only where the user is the organiser.
- One level of undo for date changes and moves; none for completing recurring tasks.
- The design says "planned" instead of "version 2", to match the roadmap.

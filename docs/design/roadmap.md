# Roadmap and open questions

Each milestone is shippable on its own and ends with tests green, `dotnet format
--verify-no-changes` clean, and the docs here updated if the design moved. Sizes are
rough: S ≈ a few days, M ≈ 1-2 weeks, L ≈ several weeks of part-time work.

## Built, planned and research

The goal is a **read-only overview** of tasks and events from many sources; see [product-scope.md](product-scope.md).

| Stage | Goals | State |
| --- | --- | --- |
| Built | General framework; Todoist, Microsoft Outlook / To Do, Google Calendar / Tasks, Jira, GitHub, GitLab; views: calendar grids, Upcoming, All tasks, Inbox | Framework, Todoist, Microsoft, Google, GitHub, Jira ([#71](https://github.com/jkruza/allmytasks/issues/71)), GitHub ([#72](https://github.com/jkruza/allmytasks/issues/72)) and GitLab ([#73](https://github.com/jkruza/allmytasks/issues/73)) (all tried on live accounts) and all views including the Inbox ([#74](https://github.com/jkruza/allmytasks/issues/74)) are in. Open: live-account checks of the providers. Also built: onboarding ([#135](https://github.com/jkruza/allmytasks/issues/135)), conflicts ([#136](https://github.com/jkruza/allmytasks/issues/136)), duplicates ([#137](https://github.com/jkruza/allmytasks/issues/137)), diagnostics ([#138](https://github.com/jkruza/allmytasks/issues/138)), update check ([#139](https://github.com/jkruza/allmytasks/issues/139)), workload glance ([#140](https://github.com/jkruza/allmytasks/issues/140)) |
| Planned | More services (to be chosen); write support for completing tasks, changing task dates and rescheduling events; in-app sign-in button ([#116](https://github.com/jkruza/allmytasks/issues/116)) | Partly built: [write-support.md](write-support.md), [#75](https://github.com/jkruza/allmytasks/issues/75). Opt-in previews exist for Todoist and Google Tasks (complete, reopen, due date), Jira and GitLab (due date only, [jira-write.md](jira-write.md), [#179](https://github.com/jkruza/allmytasks/issues/179), [gitlab-write.md](gitlab-write.md), [#181](https://github.com/jkruza/allmytasks/issues/181)), Google Calendar, Outlook and CalDAV (move an event, [outlook-write.md](outlook-write.md), [#184](https://github.com/jkruza/allmytasks/issues/184), [caldav-write.md](caldav-write.md), [#187](https://github.com/jkruza/allmytasks/issues/187)); one occurrence of a repeating event can be moved too ([repeating-events-write.md](repeating-events-write.md), [#189](https://github.com/jkruza/allmytasks/issues/189)); moving a whole series is not planned yet. Command palette ([#142](https://github.com/jkruza/allmytasks/issues/142)) is built. Also proposed: localisation ([#143](https://github.com/jkruza/allmytasks/issues/143)), database encryption ([#144](https://github.com/jkruza/allmytasks/issues/144)) |
| Research | Windows code signing ([#115](https://github.com/jkruza/allmytasks/issues/115)), macOS packaging ([#59](https://github.com/jkruza/allmytasks/issues/59)), work and school Microsoft accounts ([#118](https://github.com/jkruza/allmytasks/issues/118)), runtime plug-ins, MCP support, AI summaries and planning with local models | Unscheduled: [research.md](research.md), [#76](https://github.com/jkruza/allmytasks/issues/76), [#77](https://github.com/jkruza/allmytasks/issues/77), [#78](https://github.com/jkruza/allmytasks/issues/78) |

The milestones M1 to M6 below are the history of how the framework was built. The "Later" list that follows them
is the working list of everything else; each item belongs to one of the stages above.

## Where we are

M1 to M6 are implemented: the domain model, provider interfaces, in-memory sources, a fake
recurrence expander, the Core view logic (`AgendaService`, day/week/month/upcoming layouts,
`TaskListService`), `InMemoryStore`, and the Avalonia shell with four calendar views and All
tasks over sample data, backed by the SQLite store with settings and secret stores. The sync engine, scheduler,
source registry and the Sources / Add source UI are in; the `ical` feed provider
(`AllMyTasks.Providers.ICal`) and the real recurrence expander (Ical.Net) are in, next to the sample provider.
Clicking a calendar entry opens a read-only details pane ([details-pane.md](details-pane.md)) whose width you can drag and which is remembered ([details-pane-resize.md](details-pane-resize.md), [#124](https://github.com/jkruza/allmytasks/issues/124)); events with an online meeting show a Join button, and the organiser and attendees are listed ([meeting-url-and-attendees.md](meeting-url-and-attendees.md)).
Clicking a task, in any view, opens its read-only details with subtasks ([task-details.md](task-details.md)). Notes and descriptions written in Markdown or HTML are shown with basic formatting ([formatted-notes.md](formatted-notes.md), [#120](https://github.com/jkruza/allmytasks/issues/120)).
CalDAV (read-only, events) is in as kind `caldav`. Verified by hand against a local Radicale 3.8
only; Nextcloud and a hosted service (Fastmail/iCloud) still need a manual check with throwaway accounts.

## Milestones

### M1: Domain model and provider abstraction (M)

- `ItemKey`, `Collection`, `CalendarEvent`, `EventTime`, `TaskItem` v2, `TaskDue`,
  `Recurrence`.
- `ISource`, `ICalendarSource`, `ITaskSource` (migrated), `SyncResult`, `SyncState`,
  `SourceException` hierarchy, optional `SourceBase`.
- `InMemoryCalendarSource` and updated `InMemoryTaskSource` for tests and samples.
- `IRecurrenceExpander` interface with a simple fake; no real RRULE yet.
- Tests for invariants, time-type behaviour and migration of the aggregator to the new
  types.

*Done when*: sample events and tasks flow through the new types and the existing UI still
shows tasks.

### M2: Views over in-memory data (L)

- `AgendaService` over a fake store. Core layout builders: `DayAgenda`, `WeekLayout`,
  `MonthGrid`, `UpcomingList`, with the unit tests listed in [views.md](views.md#testing).
- `CalendarShellViewModel` and four views in Avalonia, using sample data.
- Navigation, view switching, filter toggles.
- **All tasks** view: `TaskFilter`, sort, grouping, `ITaskListService`, with tests, and
  the filter bar UI.

Doing views before real providers means they are exercised with deliberately nasty sample
data (DST days, overlaps, multi-day) instead of whatever one calendar happens to contain.

*Done when*: all four calendar views and All tasks work on sample data on Windows, macOS and Linux.

### M3: Local storage (M)

- `Storage.Sqlite` with migrations, `IItemStore`, `ISourceRepository`.
- `ISecretStore` for each OS. On Linux: Secret Service first, PIN-protected encrypted
  file otherwise (see [storage-and-sync.md](storage-and-sync.md#linux)).
- App reads views from the store; sample data is seeded through the sync path rather than
  bypassing it.

*Done when*: restarting the app shows the same data offline.

### M4: Sync engine (M)

- `SyncEngine`, scheduling, backoff, per-source status, empty-snapshot guard.
- Source status UI: last synced, errors, refresh.
- "Add source" UI driven by `ISourceFactory` schema. The dialog caps its height at 90% of the screen's working area; the form scrolls while the title and Cancel/Save stay pinned (#192).

### M5: iCalendar feed provider (M)

- `ical` kind: fetch, conditional GET, parse, map, recurrence expansion with Ical.Net.
- Fixture-based mapping tests, secret-handling tests.
- Real events visible in all four views.

*Done when*: a user can paste a public `.ics` URL and see events with correct times and
recurrences.

### M6: CalDAV (read-only) (L)

- Discovery, calendar listing, the three sync strategies, Basic auth, TLS rules.
- Collection picker (visibility, colour override).
- Verified manually against at least Radicale, Nextcloud and one hosted service (e.g.
  Fastmail or iCloud) using throwaway accounts.

*Done when*: a user can add a CalDAV account and see its calendars, kept up to date
incrementally.

### Later (unordered, not committed)

New since the refocus on a read-only overview (built unless stated):

- Jira provider: [jira-provider.md](jira-provider.md), [#71](https://github.com/jkruza/allmytasks/issues/71). Implemented with an API token, read-only unless the due-date preview is switched on ([jira-write.md](jira-write.md)); tried on a live Jira Cloud site (reading).
- GitHub provider: [github-provider.md](github-provider.md), [#72](https://github.com/jkruza/allmytasks/issues/72). Implemented read-only with a personal access token; tried on a live account.
- GitLab provider: [gitlab-provider.md](gitlab-provider.md), [#73](https://github.com/jkruza/allmytasks/issues/73). Implemented with a personal access token, including review requests; read-only unless the issue due-date preview is switched on ([gitlab-write.md](gitlab-write.md)); tried on a live instance.
- Inbox view of tasks without a date: [inbox-view.md](inbox-view.md), [#74](https://github.com/jkruza/allmytasks/issues/74). Implemented.
- Planned: more services. Write support is partly built (Todoist complete, reopen and due date; Google Calendar move, all opt-in previews, not yet tried on live accounts); the rest of it is planned: [write-support.md](write-support.md), [#75](https://github.com/jkruza/allmytasks/issues/75).
- Research, unscheduled: [research.md](research.md).

- About page in Settings: [about-dialog.md](about-dialog.md) ([#156](https://github.com/jkruza/allmytasks/issues/156)). Implemented.

Proposed 2026-11-11 (designs only, nothing built):

- Built: [first-run-onboarding.md](first-run-onboarding.md) ([#135](https://github.com/jkruza/allmytasks/issues/135)), [conflict-highlight.md](conflict-highlight.md) ([#136](https://github.com/jkruza/allmytasks/issues/136)), [duplicate-detection.md](duplicate-detection.md) ([#137](https://github.com/jkruza/allmytasks/issues/137)), [source-diagnostics.md](source-diagnostics.md) ([#138](https://github.com/jkruza/allmytasks/issues/138)), [update-check.md](update-check.md) ([#139](https://github.com/jkruza/allmytasks/issues/139)), [workload-glance.md](workload-glance.md) ([#140](https://github.com/jkruza/allmytasks/issues/140)).
- Built: [command-palette.md](command-palette.md) ([#142](https://github.com/jkruza/allmytasks/issues/142)).
- Planned: [localisation.md](localisation.md) ([#143](https://github.com/jkruza/allmytasks/issues/143)), [database-encryption.md](database-encryption.md) ([#144](https://github.com/jkruza/allmytasks/issues/144)).

Earlier items:

- `VTODO` tasks over CalDAV.
- Todoist provider (first task-only provider; proves the model is not calendar-shaped). Implemented read-only with an API
  token; see [todoist-provider.md](todoist-provider.md), tracked in [#27](https://github.com/jkruza/allmytasks/issues/27).
- Google and Microsoft providers (OAuth), all read-only:
  - Google Calendar: [google-calendar-provider.md](google-calendar-provider.md), [#28](https://github.com/jkruza/allmytasks/issues/28). Implemented read-only, same `google` source as Tasks; tried on a real account; the project's OAuth client still has to be created and verified.
  - Google Tasks: [google-tasks-provider.md](google-tasks-provider.md), [#26](https://github.com/jkruza/allmytasks/issues/26). Implemented read-only; same caveats.
  - Outlook calendar (Microsoft Graph, personal accounts): [outlook-calendar-provider.md](outlook-calendar-provider.md), [#32](https://github.com/jkruza/allmytasks/issues/32); the shared Microsoft sign-in is described there. Implemented; read-only unless the opt-in move-events preview is on ([outlook-write.md](outlook-write.md)); tried on a real account. Work and school accounts are designed (as a research item, not scheduled) in [microsoft-work-accounts.md](microsoft-work-accounts.md) ([#118](https://github.com/jkruza/allmytasks/issues/118)), not built yet.
  - Microsoft To Do (personal accounts): [microsoft-todo-provider.md](microsoft-todo-provider.md), [#24](https://github.com/jkruza/allmytasks/issues/24). Implemented read-only, same source as Outlook; tried on a real account.
- Write support (partly built, see [write-support.md](write-support.md)): complete tasks, date changes and event rescheduling; create and edit are not planned. Opt-in, off-by-default previews: Todoist and Google Tasks complete, reopen and due date, and Google Calendar, Outlook and CalDAV moving single events ([#75](https://github.com/jkruza/allmytasks/issues/75), [#184](https://github.com/jkruza/allmytasks/issues/184), [#187](https://github.com/jkruza/allmytasks/issues/187)); earlier, completing and reopening tasks for Todoist: [complete-tasks.md](complete-tasks.md), [#54](https://github.com/jkruza/allmytasks/issues/54); not yet verified on a live account. Microsoft To Do is not planned (being discontinued). Moving one occurrence of a repeating event: [repeating-events-write.md](repeating-events-write.md), [#189](https://github.com/jkruza/allmytasks/issues/189).
- System tray icon with menu, `--tray` start and close-to-tray: [system-tray.md](system-tray.md), [#39](https://github.com/jkruza/allmytasks/issues/39). Implemented.
- Launch at login with optional tray-only start: [launch-at-login.md](launch-at-login.md), [#52](https://github.com/jkruza/allmytasks/issues/52). Implemented; login launch not yet run on each OS.
- Reminders and notifications: [reminders.md](reminders.md), [#55](https://github.com/jkruza/allmytasks/issues/55). Implemented with a Linux notifier and an in-app window; Windows and macOS native notifiers wait for the installers; not yet run on a real desktop. The compact window is built: [compact-upcoming-window.md](compact-upcoming-window.md), [#141](https://github.com/jkruza/allmytasks/issues/141).
- Global search and saved filters for All tasks: [search-and-saved-filters.md](search-and-saved-filters.md), [#56](https://github.com/jkruza/allmytasks/issues/56). Implemented; not yet used against large real data sets, and the saved-filter and search screens have not been looked at on every OS.
- Meeting join links and attendees on events: [meeting-url-and-attendees.md](meeting-url-and-attendees.md), [#57](https://github.com/jkruza/allmytasks/issues/57). Implemented for Google, Outlook and iCalendar/CalDAV; Google and Outlook tried on real accounts.
- Installers and signing: [packaging.md](packaging.md) (Windows MSI and Linux packages built, unsigned, not yet tried on a release; macOS open), Windows [#58](https://github.com/jkruza/allmytasks/issues/58), macOS [#59](https://github.com/jkruza/allmytasks/issues/59), Linux [#60](https://github.com/jkruza/allmytasks/issues/60).
- Database encryption: now [database-encryption.md](database-encryption.md) (planned).

## Risks

| Risk | Mitigation |
| --- | --- |
| Time zone and recurrence bugs (the usual calendar graveyard) | Distinct all-day/timed types, one shared expander, heavy fixture and DST tests, use a mature library |
| Model too calendar-shaped for task providers | Todoist before Google/Microsoft; keep task and event types separate |
| CalDAV server quirks | Prefer standards (6578, 4791); degrade to ctag/etag diff; per-source diagnostics; test against several servers |
| Linux has no secret service | PIN-derived app-level encryption, opt-in and never plaintext; limited by the 6-digit keyspace, so documented as weak and the keyring is preferred |
| Avalonia custom panels for week/month are fiddly | All layout maths in Core and tested; panels only place precomputed boxes |
| Interface designed from one provider fits only that provider | Revisit `providers.md` after the second real provider and expect changes |

## Resolved

| Question | Decision |
| --- | --- |
| Local-only items with no provider? | No. Everything comes from a provider. |
| Where do undated tasks live? | A separate All tasks view with filtering, in M2. |
| Linux secret storage? | Secret Service (GNOME Keyring / KWallet), else app-level encryption from a 6-digit PIN. |

## Open questions

Collected from the other docs, with a proposed answer where there is one. Resolve in
discussion or an issue, then record the outcome in the decision log in
[README.md](README.md#decision-log).

| # | Question | Proposal |
| --- | --- | --- |
| 1 | Is "iCal/WebDAV" meant to mean CalDAV (calendar sync), or also plain WebDAV file hosting of `.ics` files? | CalDAV plus plain `.ics` URLs; a bare WebDAV file is just a URL |
| 5 | Encrypt database at rest? | Not now; planned as an opt-in, see [database-encryption.md](database-encryption.md) |
| 6 | Sync time-range limiting for CalDAV | Not now; sync everything |
| 7 | Default refresh interval | 15 minutes, per-source override |
| 8 | Separate projects per provider from the start, or one `Providers` project until there are two? | Own project for iCal (it brings a dependency); decide again at provider two |
| 9 | UI localisation and culture | Use OS culture for dates and week start from day one; translations planned, see [localisation.md](localisation.md) |
| 10 | App name | Decided 2026-11-01: "All My Tasks" is the official name |

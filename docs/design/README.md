# Design docs

Design for **All My Tasks**: one desktop app that shows calendars and tasks from many
providers in a single read-only overview, stored locally, with no backend of our own.
Start with [product-scope.md](product-scope.md) for the goal and the built / planned / research split.

These docs describe the intended design. They are not a spec of what exists today; the
[roadmap](roadmap.md) says what is built and in which order. When code and docs disagree,
fix whichever is wrong in the same pull request.

## Contents

| Doc | Covers |
| --- | --- |
| [architecture.md](architecture.md) | Layers, project layout, data flow, dependency rules |
| [domain-model.md](domain-model.md) | Provider-neutral `CalendarEvent` and `TaskItem`, time handling, recurrence |
| [providers.md](providers.md) | Provider abstraction, capabilities, sync contract, errors |
| [ical-caldav-provider.md](ical-caldav-provider.md) | First provider: iCalendar feeds and CalDAV, read-only |
| [google-calendar-provider.md](google-calendar-provider.md) | Google Calendar provider: OAuth sign-in, sync tokens, mapping (implemented read-only, with Google Tasks) |
| [google-tasks-provider.md](google-tasks-provider.md) | Google Tasks provider: OAuth sign-in, `updatedMin` delta sync, mapping, limits (implemented read-only) |
| [microsoft-todo-provider.md](microsoft-todo-provider.md) | Microsoft To Do tasks via Microsoft Graph, personal accounts, read-only |
| [todoist-provider.md](todoist-provider.md) | Todoist task provider: API token auth, Sync API delta, mapping, read-only |
| [outlook-calendar-provider.md](outlook-calendar-provider.md) | Outlook calendar via Microsoft Graph (personal accounts), and the Microsoft sign-in and client id shared with To Do |
| [microsoft-work-accounts.md](microsoft-work-accounts.md) | Research design: Microsoft work and school accounts, sign-in authority, tenant admin consent, fallbacks, failure modes, tests |
| [oauth-client-configuration.md](oauth-client-configuration.md) | How Microsoft and Google client IDs reach a build (release secrets), what the app does without them, Google revoke on removal; user setup steps are in [../oauth-setup.md](../oauth-setup.md) |
| [subtasks-filter.md](subtasks-filter.md) | "Include subtasks" filter: subtasks are left out of All tasks and Inbox by default |
| [views.md](views.md) | Day agenda, week, month and upcoming views and the Core logic behind them |
| [toolbar.md](toolbar.md) | Main toolbar look (title and segmented view switcher) and the All tasks filter bar |
| [details-pane.md](details-pane.md) | Right-hand details pane and the calendar entry details shown in it |
| [details-pane-resize.md](details-pane-resize.md) | Draggable splitter for the details pane: limits, remembered width, why it is not an `AppSettings` field |
| [snyk.md](snyk.md) | Snyk scans: what was found, what was fixed, what is a confirmed false positive, the `.snyk` policy |
| [app-icon.md](app-icon.md) | The three-lines logo as window, executable and tray icon, and how the files are generated |
| [design-system.md](design-system.md) | Proposal: colour and type tokens, mapping to Avalonia FluentTheme and the `seg` / `tool` / `chip` classes, light and dark, and a cleaner look for the calendar and task views |
| [system-tray.md](system-tray.md) | Tray icon and menu, `--tray` start option, close-to-tray, Linux StatusNotifier caveat |
| [graceful-shutdown.md](graceful-shutdown.md) | Guarded exit clean-up, cancelling syncs on exit, unhandled-exception logging (Windows shutdown crash) |
| [launch-at-login.md](launch-at-login.md) | Settings option to start at login on Windows, Linux and macOS, optionally tray-only |
| [complete-tasks.md](complete-tasks.md) | Complete and reopen Todoist tasks from the app: write interface, pending-changes queue, opt-in per source |
| [reminders.md](reminders.md) | Desktop notifications before events and at task due times: planner, scheduler, per-OS notifier; implementation notes |
| [search-and-saved-filters.md](search-and-saved-filters.md) | Global search over events and tasks, and saved filters for All tasks |
| [meeting-url-and-attendees.md](meeting-url-and-attendees.md) | Join links and attendees on events: model, provider mapping, display |
| [packaging.md](packaging.md) | Installers and signing for Windows, macOS and Linux, shared release decisions |
| [storage-and-sync.md](storage-and-sync.md) | Local database, credentials, cache and refresh behaviour |
| [formatted-notes.md](formatted-notes.md) | Detecting Markdown and HTML in notes and descriptions and showing basic formatting safely: whitelist, comments hidden, no scripts or iframes, Markdig and AngleSharp |
| [task-details.md](task-details.md) | Read-only details of a clicked task: fields, subtasks, where the data comes from |
| [settings.md](settings.md) | Settings dialog, persistence of app preferences, week start |
| [about-dialog.md](about-dialog.md) | About page in Settings (the first release, implemented): version, site and GitHub links, whether the build has built-in OAuth client IDs (never the values) |
| [settings-layout.md](settings-layout.md) | Settings dialog layout: side navigation with four pages instead of one long column |
| [ci-docs-only-changes.md](ci-docs-only-changes.md) | How CI skips build and test for docs-only changes while required checks still report |
| [verified-commits.md](verified-commits.md) | Signed commits on main: squash-only merges, Claude branch commits stay unsigned, SSH signing for Jarek |
| [project-site.md](project-site.md) | The static project page published on GitHub Pages and how it is deployed |
| [site-downloads.md](site-downloads.md) | The download section of the site, filled from the latest release and prerelease at deploy time |
| [product-scope.md](product-scope.md) | The goal (a read-only overview), what is built, planned and being researched |
| [jira-provider.md](jira-provider.md) | Jira Cloud issues assigned to me (implemented; not yet tried on a live site) |
| [jira-write.md](jira-write.md) | Changing the due date of a Jira issue (opt-in preview, third write slice) |
| [github-provider.md](github-provider.md) | GitHub issues and pull requests assigned to me or awaiting review (implemented, read-only) |
| [gitlab-provider.md](gitlab-provider.md) | GitLab issues and merge requests, gitlab.com and self-managed (implemented; not yet tried on a live instance) |
| [gitlab-write.md](gitlab-write.md) | Changing the due date of a GitLab issue (opt-in preview, fourth write slice) |
| [outlook-write.md](outlook-write.md) | Moving Outlook calendar events (opt-in preview, fifth write slice) |
| [caldav-write.md](caldav-write.md) | Moving CalDAV events (opt-in preview, sixth write slice) |
| [repeating-events-write.md](repeating-events-write.md) | Moving one occurrence of a repeating event (seventh write slice) |
| [hidden-links.md](hidden-links.md) | Details pane shows links as an Open link button with the address as tooltip, not as text |
| [inbox-view.md](inbox-view.md) | Inbox view of tasks without a date (implemented) |
| [write-support.md](write-support.md) | Planned: complete tasks, change dates, reschedule events; how the Todoist preview fits |
| [research.md](research.md) | Unscheduled topics: runtime plug-ins, MCP support, local-model AI summaries |
| [first-run-onboarding.md](first-run-onboarding.md) | Implemented: welcome state, guided add-source, first-sync checklist |
| [conflict-highlight.md](conflict-highlight.md) | Implemented: mark overlapping events across calendars |
| [duplicate-detection.md](duplicate-detection.md) | Implemented (events; tasks first cut): show one entry for the same meeting or issue from two sources |
| [source-diagnostics.md](source-diagnostics.md) | Implemented: per-source health details and a secret-free copyable report |
| [update-check.md](update-check.md) | Implemented: opt-out, notify-only check for a new release |
| [workload-glance.md](workload-glance.md) | Implemented: meeting hours and tasks due per day for the coming week |
| [compact-upcoming-window.md](compact-upcoming-window.md) | Implemented: small window with the next entries |
| [command-palette.md](command-palette.md) | Implemented: Ctrl+K jump to dates, views, filters, sources and items |
| [localisation.md](localisation.md) | Proposed: UI strings in resources, Polish first |
| [database-encryption.md](database-encryption.md) | Proposed: opt-in encryption of the local cache |
| [roadmap.md](roadmap.md) | Milestones and open questions |

## Goals

- One **common model** for calendar events and one for tasks, whatever the provider.
- A **read-only overview**: see tasks and events from many sources in one place to get a
  better picture of the work to be done. Changing things is a planned, narrow addition
  ([write-support.md](write-support.md)).
- A **provider interface** so adding Todoist, Google, Microsoft, Jira, GitHub, GitLab or CalDAV does not touch
  views or storage.
- **Views**: the calendar grids (day agenda, week, month), upcoming, **All tasks** with filtering, and an
  **Inbox** of tasks without a date ([inbox-view.md](inbox-view.md)).
- **Local-first**: all data and credentials stay on the user's machine. No cloud backend,
  no account with us, no telemetry.
- First calendar provider was **iCalendar / WebDAV (CalDAV), read-only**.

## Non-goals (for now)

- Writing back to providers (create, edit, delete, complete). The app is a read-only overview.
  Write support will add only completing tasks, changing task dates and rescheduling events
  ([write-support.md](write-support.md)); the design leaves room for it, see
  [providers.md](providers.md#write-support-later). Todoist completion, built earlier, stays as an
  opt-in preview.
- **Local-only items.** Every event and task comes from a configured provider; the app
  has no built-in store of its own items and no "Local" provider.
- Sync between a user's own devices.
- Attendee management, invitations, free/busy scheduling.
- Mobile or web builds.
- Reminders and notifications: added alongside the first release, see [reminders.md](reminders.md).
- Runtime plug-ins, MCP support and AI features: research only, see [research.md](research.md).

## Decision log

Short record of decisions that shape everything else. Change one by editing this table
and the doc it points to.

| # | Decision | Why | Details |
| --- | --- | --- | --- |
| 1 | Core is UI-free; views only render what Core computes | Testable layout logic, matches existing `CLAUDE.md` rule | [architecture.md](architecture.md) |
| 2 | Events and tasks are separate types sharing a small set of concepts, not one type | They differ in time semantics, completion and recurrence; one type becomes a bag of nullable fields | [domain-model.md](domain-model.md) |
| 3 | All-day and timed values are distinct types, never a `DateTimeOffset` at midnight | Midnight-as-all-day breaks across time zones | [domain-model.md](domain-model.md#time) |
| 4 | Providers return normalised data; recurrence is expanded in Core, not by providers | One implementation, same behaviour for every provider | [domain-model.md](domain-model.md#recurrence) |
| 5 | Providers sync into a local SQLite cache; views read only from the cache | Instant startup, offline use, one query path | [storage-and-sync.md](storage-and-sync.md) |
| 6 | Credentials live in the OS secret store, never in the database or config files | Matches `CLAUDE.md`: keep credentials out of the repo and logs | [storage-and-sync.md](storage-and-sync.md#credentials) |
| 7 | Provider capabilities are expressed as small interfaces, not flags on one big one | A read-only source cannot be handed to code that writes | [providers.md](providers.md#shape) |
| 8 | Tasks get their own "All tasks" view (list + filters); the four calendar views show dated items only | Undated tasks have no place on a calendar; a list suits triage | [views.md](views.md#all-tasks) |
| 9 | Linux secrets: Secret Service (GNOME Keyring / KWallet) first, else app-level encryption keyed from a 6-digit PIN | Matches the other OSes when a keyring exists; an explicit, honest fallback when it does not | [storage-and-sync.md](storage-and-sync.md#credentials) |
| 10 | First provider handles both plain `.ics` URLs and CalDAV | `.ics` is the simplest useful thing; CalDAV reuses the same parsing | [ical-caldav-provider.md](ical-caldav-provider.md) |
| 11 | Week start is Sunday or Monday, default follows the OS culture (Monday when the culture starts elsewhere) | Right for most users on first run; two options is all that was asked for | [settings.md](settings.md#week-start) |
| 12 | Details of a clicked entry open in a docked right pane, not a popover or dialog; one host shows any kind of details | Same behaviour in every view, no window ownership issues, room for long text | [details-pane.md](details-pane.md) |
| 13 | The product is a read-only overview of tasks and events. Built: framework, Todoist, Microsoft, Google, Jira, GitHub, GitLab, and the calendar grids, Upcoming, All tasks and Inbox views. Planned: more services and write support limited to completing tasks, changing task dates and rescheduling events | Jarek, 2026-11-01. Seeing everything in one place is the value; writing multiplies risk and conflict handling | [product-scope.md](product-scope.md), [write-support.md](write-support.md) |
| 14 | Todoist completion (built before decision 13) is kept as an opt-in, off-by-default preview of write support, not extended to other providers until write support is started | Keeps the proven write path without widening version 1 | [write-support.md](write-support.md#todoist-completion-today) |
| 15 | Provider and Inbox questions settled: Jira, GitHub and GitLab stay with the proposals in their docs (no extra JQL, no Enterprise/Server, repository-only grouping); GitLab review requests are shown for now, other To-Do items later; start-date-only tasks count as undated in the Inbox | Jarek, 2026-11-01. Keeps the first cut small while covering review work | [jira-provider.md](jira-provider.md), [github-provider.md](github-provider.md), [gitlab-provider.md](gitlab-provider.md), [inbox-view.md](inbox-view.md) |
| 16 | No more version 1 / version 2 split. Items are built, planned or research; GitHub `v1` / `v2` labels and milestones and the "Version 2:" / "Research:" issue-title prefixes are dropped. Windows code signing moves to research | Jarek, 2026-12-09. Version numbers promised a schedule the project does not have; labels say enough | [product-scope.md](product-scope.md) |

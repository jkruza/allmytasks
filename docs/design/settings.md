# Settings

The first settings UI: a **Settings** dialog opened from the toolbar. It starts with one
setting, **week start**, and is built so the next settings are a row each, not a redesign.

## Goals

- A Settings dialog that owns persistence of app-wide preferences in one place.
- Week start: **Sunday** or **Monday**. Every view that lays out weeks follows it, and a change
  applies immediately, with no restart.
- Room to grow: adding a setting should touch one record, one view model property and one row.

## Non-goals

- Per-source settings (they stay in the Sources window) and credential/PIN settings (see
  [storage-and-sync.md](storage-and-sync.md#credentials)).
- Saturday as week start. The earlier idea in [views.md](views.md#week) is dropped: the request
  is Sunday or Monday, and locales that start on Saturday fall back to Monday (below).
- Theme, language, time format. Not designed here.

## Week start

`WeekStartSetting` has three values:

| Value | Meaning |
| --- | --- |
| `System` (default) | Follow the OS culture's first day of week |
| `Sunday` | Weeks start on Sunday |
| `Monday` | Weeks start on Monday |

**Default.** `System`, i.e. locale-based. The dialog shows the current result, such as
"System default (Monday)", so the user can see what it resolves to. When the culture's first
day is neither Sunday nor Monday (some Middle East locales use Saturday), `System` resolves to
**Monday**, the ISO 8601 choice, because only those two are supported. The resolution is a pure
Core function, `WeekStart.Resolve(setting, culture)`, with tests.

**Why not a plain Sunday/Monday default.** A fixed default is wrong for half of users on first
run. Locale already drives this today (`CultureInfo.CurrentCulture`), so keeping it as the default
changes nothing for existing users.

### What follows the setting

All code that decides where a week starts takes a `DayOfWeek` from `ViewContext.FirstDayOfWeek`;
the shell is the only place that reads the setting.

- Week view: columns, and the title range (`WeekLayout.StartOfWeek`).
- Month view: grid start and weekday header row (`MonthGrid`).
- Previous/next and "today" in the week view move by 7 days and are unaffected.
- Day, Upcoming and All tasks have no week layout. The "This week" bucket in All tasks is
  relative to now and not part of this change.

"Hide weekends" in the week view still hides Saturday and Sunday by name, whatever the first day.

## Persistence

Stored as JSON under the key `settings.app` in the existing `settings` table (see
[storage-and-sync.md](storage-and-sync.md)), through `ViewStateStore`:

```json
{
  "weekStart": "System", "accent": "blue", "closeToTray": true, "launchAtLogin": false, "startInTrayAtLogin": false,
  "remindersEnabled": true, "eventReminderMinutes": 10, "remindAboutTasks": true,
  "dateOnlyTaskReminderTime": "09:00", "snoozeMinutes": 10,
  "checkForUpdates": true, "highlightConflicts": true, "countAllDayBusy": false, "onboardingDismissed": false,
  "hideDuplicateEvents": true, "hideDuplicateTasks": false,
  "showWorkload": true, "workloadMeetingHours": 6, "workloadTasks": 8,
  "compactLimit": 8, "compactAlwaysOnTop": false, "compactOpacityPercent": 100, "compactHideWhenMainFocused": false
}
```

- An unknown or missing value reads as the default. Unknown extra fields are ignored, so an older
  build reading a newer file does not fail.
- Saving never throws into the UI (same rule as other preferences).

Other persisted keys (written through `ViewStateStore` or `ISettingsStore`):

| Key | Holds |
| --- | --- |
| `view.shell` | Selected view and the shared filter toggles |
| `view.tasks` | The All tasks filter, sort and grouping, and the id of the saved filter in use (`FilterId`) |
| `view.compact` | Position and size of the compact window ([compact-upcoming-window.md](compact-upcoming-window.md)) |
| `view.details` | Width of the details pane after the user dragged it ([details-pane-resize.md](details-pane-resize.md)) |
| `filters.tasks` | The user's [saved All tasks filters](search-and-saved-filters.md#saved-filters): `{"version":1,"filters":[...]}` |

`AppSettings` (immutable record) is the single shape. `SettingsService` holds the current value,
loads it at startup, saves on change and raises `Changed`. The shell subscribes and reloads the
current view.

## Dialog

`SettingsWindow` is opened by `DialogService.ShowSettingsAsync`, which uses the existing
`GetDialogOwner` helper so it opens in front of the window the user is working in (the Sources
window included). Opened from a toolbar button next to Sources.

- Changes apply as they are made; one **Close** button. No Save/Cancel, so there is no
  half-applied state.
- The dialog has side navigation with five pages, **Appearance**, **Calendar**, **Notifications**, **System** and **About** ([settings-layout.md](settings-layout.md)); rows are grouped under quiet headings inside a page (**Appearance**, **Calendar**, **Workload**, **Notifications**, **Startup**, **Window**, **Updates**). **About** is read-only: version, links, built-in client status ([about-dialog.md](about-dialog.md)).
- **Appearance** has *Accent colour*: Blue (default), System accent, or a colour of the collection palette (`accent`, see [design-system.md](design-system.md#decisions)). It applies immediately: `AccentService` swaps `AmtAccentColor` and Fluent's palette accent. System accent reads the OS value and falls back to blue where the platform gives none; `AccentColors.Resolve` in Core holds the rules. Collection colours and overdue red are unaffected.
- **Calendar** also has *Highlight overlapping events* and *Count all-day events that are marked busy* ([conflict-highlight.md](conflict-highlight.md)), and *Show the same event once* (on) and *Show the same task once* (off) ([duplicate-detection.md](duplicate-detection.md)).
- **Workload** has the switch for the Upcoming strip and the two limits at which a day counts as heavy ([workload-glance.md](workload-glance.md)).
- **Updates** has *Check for new versions* ([update-check.md](update-check.md)). Source diagnostics have no setting; verbose logging is a switch in the Sources window ([source-diagnostics.md](source-diagnostics.md)).
- **Notifications** has *Show reminders*, how long before events, whether to remind about tasks, the time for tasks with a date but no time, and the snooze length. See [reminders.md](reminders.md).
- **Startup** has *Launch All My Tasks when I log in* and its sub-option *Start minimized to tray*. See [launch-at-login.md](launch-at-login.md).
- **Window** has *Keep running in the system tray when the window is closed* (`closeToTray`, default on). See [system-tray.md](system-tray.md). **Small window** (also on the System page) has the number of entries, always on top, opacity and hide-while-main-is-in-front for the [compact window](compact-upcoming-window.md).
- `SettingsViewModel` is thin: it exposes the options and writes through `SettingsService`.

## Tests

- `WeekStart.Resolve`: Sunday/Monday explicit, `System` with `en-US` (Sunday), `pl-PL`/`en-GB`
  (Monday), a Saturday-first culture (Monday).
- Settings round trip through a settings store, missing/corrupt/unknown values read as default.
- Shell: changing the setting reloads and the week/month contexts get the new first day.
- Existing month and week tests already cover both first days.

## Rollout

Single PR. No migration (new key in an existing table).

## Implementation notes

- Core: `Settings/WeekStartSetting.cs` (`WeekStartSetting`, `WeekStart.Resolve`) and `Settings/AppSettings.cs`
  (record, tolerant `Parse`, `ToJson`). Tests in `AppSettingsTests`.
- App: `SettingsService` (current value, save, `Changed`), `SettingsViewModel`, `SettingsWindow`,
  `DialogService.ShowSettingsAsync`, a gear button in the toolbar.
- `CalendarShellViewModel` no longer reads `CultureInfo` for the first day; it asks `SettingsService`
  and reloads on `Changed`.
- To add a setting: a property on `AppSettings` (and its `Parse`/`ToJson`), a property on
  `SettingsViewModel`, a row on the right page of `SettingsWindow.axaml`.

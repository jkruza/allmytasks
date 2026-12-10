# Compact upcoming window

Tracked in [#141](https://github.com/jkruza/allmytasks/issues/141). **Status: implemented; not yet looked at on every OS.**

## Goal

A small window that shows the next few entries, so the overview can sit on a corner of the screen without the full
app. [reminders.md](reminders.md) lists "compact upcoming widget" as still open, and [views.md](views.md#upcoming)
calls Upcoming the likely tray or compact view.

## Design

- Opened from the tray menu (**Coming up (small window)**, [system-tray.md](system-tray.md)) and with **Ctrl+Shift+U** in the main window; the same shortcut or the tray item closes it again. A system-wide hotkey is not built: it needs native code per OS. The window remembers position and size (`view.compact`).
- Content: the same `UpcomingList` as the Upcoming view, limited to the next N entries (default 8) plus an Overdue
  count. Row: time, title, collection colour dot, source badge. A "Now" marker when something is on.
- Click a row: opens the main window on that entry's details. No editing, no checkboxes before write support.
- Options, in Settings > System > Small window: entries to show (3 to 20, default 8), always on top (off by default), opacity (40 to 100 %), hide while the main window is in front (off by default).
- Narrow layout, minimum about 280 px wide, using the design-system tokens, light and dark.

## Platform notes

- Always-on-top works on Windows and macOS; on Linux Wayland it is a compositor decision and may be ignored.
  Say so in Settings rather than hiding the option.
- Some Linux desktops cannot show a tray flyout, so a normal small window is the common denominator; a native
  flyout is not planned.

## Implementation

- Core: `CompactUpcoming.Build` takes the first N entries of `UpcomingList` (overdue tasks are counted, not listed, and
  the number left over becomes "+N more"). "Now" marks a timed event that has started and not ended; tasks and all-day
  entries are never "Now". `WindowBounds.Restore` brings saved bounds back on a visible screen and keeps the minimum size.
- Settings: `compactLimit`, `compactAlwaysOnTop`, `compactOpacityPercent`, `compactHideWhenMainFocused` in `AppSettings`
  ([settings.md](settings.md)). Position and size are stored with `ViewStateStore` under `view.compact`, in pixels.
- App: `CompactUpcomingViewModel` loads the next 14 days like the Upcoming view; `CompactWindowService` owns the one window,
  and refreshes it after a sync, a task change, a settings change and once a minute (for the "Now" marker).
- Clicking a row shows the main window on that entry; the overdue line opens All tasks limited to overdue.

## Testing

`CompactUpcomingTests` (limit and its range, overdue count, "Now", empty state) and `WindowBoundsTests` (kept, moved off a
gone screen, pulled in, most-overlapped screen, minimum and maximum size, NaN) in Core. The window itself, always-on-top and
the hide-when-focused option were not run on a real desktop here.

## Decisions

- Same process as the main window, no second process.
- No refresh rate of its own: it follows the sync and change notifications, plus the one-minute tick.

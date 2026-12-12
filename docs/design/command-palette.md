# Command palette

Tracked in [#142](https://github.com/jkruza/allmytasks/issues/142). **Status: implemented.**

## Goal

One keyboard shortcut (Ctrl+K, Cmd+K on macOS) opens a box where typing finds a target: go to a date, switch view,
open a saved filter, jump to a source's page, or find an item. It builds on
[global search](search-and-saved-filters.md#global-search) and the view keys proposed in [views.md](views.md#navigation-and-shared-state).

## Design

- A centred overlay with one text box and a result list; Esc closes, Up/Down choose, Enter runs.
- Result groups, in order: **Commands** (views, "Go to today", "Refresh all", "Open Settings"), **Dates**
  (typed `next friday`, `2026-12-24`, `tomorrow`), **Saved filters**, **Sources**, **Items** (the global search results,
  limited to the top few).
- Matching reuses the word-prefix, accent-insensitive rule of global search ([matching](search-and-saved-filters.md#matching)).
- Date parsing is a small Core parser using the OS culture and week start; it accepts only unambiguous forms and
  returns nothing otherwise. See [Date phrases](#date-phrases).
- Every command is registered with an id, a title, optional keywords and an action (`PaletteCommand`). Adding a command later (for example
  "Reschedule", a planned write action) needs no change in the palette.
- No telemetry and no history beyond "recently used" ordering kept in settings: only the ids of the last eight commands
  that were run, never what was typed. With an empty box the palette lists those recent commands, and nothing on a
  fresh install.
- A **Sources** result opens the Sources window (there is no per-source page yet). A **Saved filters** result switches to
  All tasks and applies the filter. An **Items** result shows an event on its day, or a task's details.

## Date phrases

All are case and accent insensitive; day and month names are the English ones and those of the OS culture.

| Typed | Result |
| --- | --- |
| `today`, `tomorrow`, `yesterday` | That day |
| `2026-12-24` | That day (ISO form only; `12/10/2026` is ambiguous and is ignored) |
| `friday`, `fri` | The next Friday, today if today is Friday |
| `next friday` | Friday of the following week; "week" starts on the configured first day of the week |
| `in 3 days`, `in 2 weeks` | Today plus that many days or weeks (1 to 1000) |
| `24 dec`, `dec 24` | The next 24 December, this year or next; `29 feb` finds the next leap year |
| `24 dec 2027` | That day |

Choosing a date result opens the Day view on that date.

## Accessibility

Focus moves into the box on open and back to the previous control when the palette is cancelled (when a result runs,
that command decides where focus goes). Results are exposed as a list; because focus stays in the box, a polite live
region announces the selected result ("Title, detail, 2 of 5"). This has not yet been tried with a screen reader.
Items alternate between events and tasks so neither kind hides the other. A failing lookup shows a short hint, and a
failing settings write never stops a command from running. All commands remain reachable through menus and toolbar; the palette is an addition.

## Core changes

`CommandCatalog` (command definitions and ranking), `DateExpressionParser` and `RecentCommands` in Core, unit-tested. The overlay is
one view, one view model.

## Testing

Ranking with ties, accent folding, date phrases in two cultures and with Monday and Sunday week start, empty
query shows recent commands, long result lists are capped.

## Decisions

- One shortcut only: Ctrl+K (Cmd+K on macOS). Ctrl+F stays plain search.
- The palette is a small overlay over the main window; clicking outside it or pressing Esc closes it and focus returns to
  where it was.

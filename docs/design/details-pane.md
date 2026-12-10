# Details pane and calendar entry details

Clicking an event or dated task in any calendar view shows its details in a pane on the
right of the main window. This doc covers the pane itself (a host other detail views, such
as task details, plug into) and what the calendar entry details show. The first release is read-only, like
the rest of the app.

## Goals

- Click (or keyboard-activate) any entry in Day, Week, Month or Upcoming and see everything
  the app knows about it, without leaving the view.
- One pattern for "show details of the selected thing", shared with the task details work.
- Read-only, except for the opt-in write preview: when a source allows changes the pane offers a due date editor for tasks and a Move control for events ([write-support.md](write-support.md#first-slice-built)). Nothing else writes back to a provider.

## Non-goals

- Editing, deleting, RSVP. See [providers.md](providers.md#write-support-later).
- Responding to invitations or inviting people. The pane shows the organiser, the attendees and their answers, and a
  Join button for an online meeting, read-only ([meeting-url-and-attendees.md](meeting-url-and-attendees.md)).
- Rendering HTML descriptions or auto-linking text inside descriptions.

## Decision: a docked pane, not a popover or a dialog

| Option | For | Against |
| --- | --- | --- |
| Popover anchored to the entry | Close to the click | Hard to place in Week and Month where entries sit at window edges and are tiny; long descriptions need a scrolling popup; selected text and links inside popups behave differently per platform |
| Modal dialog | Plenty of room | Blocks the window for a read-only glance; needs the dialog-owner handling in `DialogService`; one more window to manage on every click |
| **Docked right pane** | Same behaviour in every view; no window or popup ownership issues; room for long text; stays open while the user clicks through entries; keyboard and screen reader friendly | Takes about 340 px from the content while open (the user can resize it, see [details-pane-resize.md](details-pane-resize.md)) |

The pane wins because it is the only option that needs no per-view placement logic and no
extra windows. It is closed by default, so the cost is paid only while the user is reading
details. Week and Month use uniform grids, so they simply get narrower.

## The pane host

`CalendarShellViewModel` exposes one property:

```csharp
object? SelectedDetails   // null = pane closed
```

`MainWindow.axaml` shows a pane on the right, with a draggable splitter between it and the view (width 260 to 640 px, remembered: [details-pane-resize.md](details-pane-resize.md)). It is visible when `SelectedDetails` is not
null and renders it with a `ContentControl` whose `DataTemplate`s map details view models
to views. A header with a Close button sits above the content.

- `ShowDetails(...)` sets `SelectedDetails`; `CloseDetailsCommand` sets it to null.
- **Esc** closes the pane (handled in `MainWindow`, ignored while typing in a text box).
- The pane closes when the user changes view mode or date, because what was selected is no
  longer on screen. It stays open across background syncs and shows the data as it was when
  it was opened; click the entry again to refresh.
- Adding another kind of details is: a view model, a view, a `DataTemplate` entry.

Entries are activated through the `EntryActivation` attached behaviour (`Controls/`). Setting
`EntryActivation.Enabled="True"` on an entry template makes it focusable, opens details on
click and on Enter or Space, and finds the shell through the window's `DataContext`. This
keeps `EntryItem` and the per-view view models free of references to the shell.

## What the calendar entry details show

Built in Core by `EntryDetailsBuilder` from an `AgendaEntry` so it is unit-tested; the view
model only exposes it. Rows that have no value are not shown.

| Row | Source | Notes |
| --- | --- | --- |
| Title | `Title` | Empty title shows "(no title)" like the other views |
| When | `Start`/`End`/`IsAllDay` of the **occurrence** | Display time zone. All-day: date or date range with day count. Multi-day timed: both dates. Never the series' first start |
| Repeats | `Recurrence` | Plain-language summary such as "Every 2 weeks on Monday, Wednesday, 10 times". Monday to Friday reads "Every weekday". Rules the summariser does not understand show "Repeats (custom rule)". Overrides add "This occurrence was changed" |
| Where | `Location` | Plain text |
| Calendar | collection name + colour | Plus the source name, e.g. "Work, from Fastmail" |
| Status | `Status` | Only shown when Tentative or Cancelled |
| Show as | `Availability` | Only shown when Free |
| Categories | `Categories` | Comma separated |
| Link | `Url` | An "Open link" button with the address as its tooltip, never as text; only `http` and `https` links are offered ([hidden-links.md](hidden-links.md)) |
| Description | `Description` | Selectable, scrolls; Markdown and HTML are shown with basic formatting ([formatted-notes.md](formatted-notes.md)). Capped at 20 000 characters with a "…" so a huge feed value cannot stall the UI |
| Last changed | `LastModified` | Small print, when the provider supplies it |

Dated tasks that appear in the calendar views, and rows of the All tasks view, open the
task details instead, which also show subtasks and the parent: see
[task-details.md](task-details.md). The host did not change for that; it is one more view
model, view and `DataTemplate`.

### Text safety

Descriptions, locations and titles come from third-party feeds. They are only ever shown
as text in selectable text blocks, never parsed as markup, and links are only opened from
the explicit link button after a scheme check.

## Core types

```csharp
public sealed record DetailRow(string Label, string Value);

public sealed record EntryDetails(
    string Title,
    bool IsTask,
    string AccentColor,                // collection colour, #RRGGBB
    IReadOnlyList<DetailRow> Rows,     // When, Repeats, Where, Calendar, Status, ...
    Uri? Link,                         // http/https only, else null; shown as a button tooltip, not a row
    string? Description);

public static class EntryDetailsBuilder
{
    public static EntryDetails Create(AgendaEntry entry, TimeZoneInfo zone, string? sourceName);
}

public static class RecurrenceDescriber
{
    public static string Describe(Recurrence recurrence);
}
```

## Accessibility

- Entries are focusable and announce their existing spoken text; Enter or Space opens
  details.
- Opening moves focus to the pane's Close button. Closing leaves focus on the window, so the
  keyboard shortcuts keep working.
- The pane has an automation name ("Details for <title>").

## Testing

- `EntryDetailsBuilder`: timed single-day, timed multi-day, all-day single and multi-day,
  zero-length point, display zone differing from the stored zone, missing optional fields
  produce no rows, empty title, long description cap, non-http links, tasks.
- `RecurrenceDescriber`: daily, weekly with days and interval, monthly, yearly, `COUNT`,
  `UNTIL`, `RDATE`-only, unknown rule.
- UI wiring (pane, click, Esc) is checked by hand on Windows, Linux and macOS: see the
  manual checklist in the pull request.

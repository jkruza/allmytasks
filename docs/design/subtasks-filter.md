# Subtasks filter ("Include subtasks")

Tracked in [#174](https://github.com/jkruza/allmytasks/issues/174). **Status: implemented.**

## Problem

Subtasks usually have no due date of their own, so the [Inbox](inbox-view.md) listed them as unplanned items even when
the parent task was already scheduled. They are not waiting for triage; they belong to a planned parent.

## Design

- `TaskFilter` gains `IncludeSubtasks`, **false by default**. When false, `Matches` rejects every task that has a
  `ParentKey`. It is one more AND-ed condition, so it needs no special case in `TaskListService`.
- The All tasks list, the Inbox and the Inbox count all go through `TaskFilter.Matches`, so they stay in step: the
  badge counts what the list shows.
- The toolbar has an **Include subtasks** checkbox next to the filter chips ([toolbar.md](toolbar.md)). Turning it on
  counts as an active filter (it enables "Clear filters", which turns it back off). The Inbox keeps the checkbox,
  because narrowing an inbox is still useful.
- With it on, the old behaviour returns: subtasks nest under a parent that is in the list, or stand alone when the
  parent is filtered out ([views.md](views.md#all-tasks)).
- With it off, subtasks are not nested in the list either. They stay visible under their parent in the
  [details pane](task-details.md), whatever the filter says.
- The setting is part of a [saved filter](search-and-saved-filters.md#saved-filters) and of the remembered view state.
  Saved filters and state written before this change have no value, which reads as false.

## Scope

Applies to the views driven by `TaskFilter`: All tasks and Inbox (and global search is unchanged). Day, Week, Month and
Upcoming show tasks that have a date of their own; a subtask with its own due date is still planned and so still appears
there. Changing that is left for a follow-up if wanted.

## Tests

`TaskFilter` hides subtasks by default; including them restores nesting; Inbox excludes the undated subtask of a dated
parent, includes it when asked, and the count matches the list in both cases; saved filters round-trip the value.

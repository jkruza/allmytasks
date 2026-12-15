# Google Tasks write support

Second slice of [write support](write-support.md), tracked in [#172](https://github.com/jkruza/allmytasks/issues/172)
(part of [#75](https://github.com/jkruza/allmytasks/issues/75)). **Status: built as an opt-in preview; not yet tried
on a live Google account.** The provider itself is described in [google-tasks-provider.md](google-tasks-provider.md).

## What it does

Three actions on Google Tasks, the same set Todoist has:

- **Complete** a task and **reopen** it.
- **Change or clear its due date.**

Nothing else: no creating, no editing of titles or notes, no moving between lists, no deleting.

## How it works

- **Opt-in, own switch.** A new per-source switch `allowTaskChanges`, "Allow All My Tasks to complete and re-date tasks in
  Google Tasks (preview)", off by default. It is separate from the Calendar switch (`allowChanges`), so someone who only
  wants to move events is never asked for the Tasks write permission, and the other way round.
- **Scope.** With the switch on the source asks for `https://www.googleapis.com/auth/tasks` instead of
  `tasks.readonly` (it includes read access). The app records which scopes the saved sign-in has; when the source needs
  more, it drops the saved refresh token and asks once for a new sign-in. Switching it off again keeps working with the
  wider sign-in.
- **Project OAuth client.** The Google Cloud project behind the app's OAuth client must list the `tasks` scope on its
  consent screen ([oauth-setup.md](../oauth-setup.md)). Without it the new sign-in is refused and the source stays
  as it was. Users with their own client add the scope to it.
- **Writable collections.** With the switch on, every task list of the account is writable (`IsReadOnly = false`); the
  Tasks API has no per-list access role. With it off, task lists stay read-only. One `WritableGoogleSource` serves both
  switches and implements `IWritableTaskSource` and `IWritableCalendarSource`; the read-only state of each collection
  decides what the app offers, and the methods refuse a kind whose switch is off.
- **Same write path as Todoist.** Local first through the pending-changes queue: the change shows at once, survives a
  restart, is delivered on the next sync and shown as failed if it cannot be. Undo and the details pane are unchanged.

## Google's API

All calls are `PATCH https://tasks.googleapis.com/tasks/v1/lists/{list}/tasks/{task}`:

| Action | Body |
| --- | --- |
| Complete | `{"status":"completed"}` (Google sets the completion time) |
| Reopen | `{"status":"needsAction","completed":null}` |
| Set due date | `{"due":"2026-12-20T00:00:00.000Z"}` |
| Clear due date | `{"due":null}` |

- **Day only.** Google Tasks keeps a date, not a time. A due with a time (which another provider's task could carry
  into a re-date, or a picker that has a time) is sent as its own calendar day, as midnight UTC. This matches how the
  provider reads due dates ([google-tasks-provider.md](google-tasks-provider.md)): the day is never shifted by a time zone.
- **No repeating tasks.** The Tasks API has no repeating tasks, so the "repeating tasks cannot be re-dated" rule never applies.
- **Explicit nulls.** The usual request bodies leave out empty values, but reopening and clearing need a real `null`, so
  those two bodies write it out.
- **No version check.** Unlike events, Tasks changes are last-write-wins, as with Todoist: the interface carries no base
  version for tasks and a task has no `updated`-based rule in the design. A task deleted in Google answers 404 and is
  reported as not found, which the app shows as gone.
- **Retries.** The same retry rules as every Google call (waiting on a short `Retry-After`).

## Not in this slice

Microsoft To Do and Outlook, Jira and GitLab due dates, CalDAV, repeating events, and any creating, editing or deleting.

## Unverified

Built from Google's documentation and fakes only. To check on a live account:

- That `status: completed` completes a task and that `status: needsAction` with `completed: null` reopens one.
- That `due` as midnight UTC shows as the intended day in Google Tasks and Calendar, and `due: null` clears it.
- The new sign-in: switching the Tasks switch on for an existing source opens the browser once and works after.
- What Google answers for tasks it manages itself (from Google Docs or Chat), which may refuse changes.
- What a subtask does when its parent is completed.

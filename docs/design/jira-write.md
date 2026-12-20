# Jira write support: due dates

Third slice of [write support](write-support.md), tracked in [#179](https://github.com/jkruza/allmytasks/issues/179)
(part of [#75](https://github.com/jkruza/allmytasks/issues/75)). **Status: built as an opt-in preview; not yet tried
on a live Jira site.** The provider itself is described in [jira-provider.md](jira-provider.md).

Chosen by Jarek on #75 ("go with 2"): the next slice should need no new OAuth scopes or app changes, so it is a provider
that signs in with a personal API token. Jira came first; GitLab due dates followed as the fourth slice ([gitlab-write.md](gitlab-write.md)).

## What it does

One action on Jira issues: **change or clear the due date.**

Not offered: completing, reopening or closing an issue. Done in Jira is a workflow transition whose names, rules and
required fields differ per project, so the app does not guess them (the "open question" in
[write-support.md](write-support.md)). The checkbox and "Mark as done" are not shown for Jira tasks; the due-date picker is.
Nothing else is written: no creating, no editing of titles, descriptions or priorities, no assigning, no comments.

## How it works

- **Opt-in, own switch.** A per-source switch `allowChanges`, "Allow All My Tasks to change due dates in Jira (preview)",
  off by default. Off, the source is exactly as before: read-only task lists, no write code reachable.
- **No new permission in the app.** The API token already carries everything the user's account may do, so there is
  nothing to ask for. Whether an edit works is decided by Jira: the account needs the Edit issues permission on the project,
  and the issue's screen must show the Due date field.
- **Writable lists.** With the switch on, every Jira project list is writable (`IsReadOnly = false`). The source
  implements `IWritableTaskSource` and says `SupportedChanges = DueDate` (see below).
- **Same write path as the other providers.** Local first through the pending-changes queue: the new date shows at
  once, survives a restart, is delivered on the next sync, is shown as failed if Jira refuses it. Retry, Discard and the one
  level of Undo work as for Todoist and Google Tasks.
- **Partial capability.** `IWritableTaskSource` gets `TaskChangeKinds SupportedChanges` (default: everything), so a source can
  be writable without being able to complete tasks. The app offers the due-date picker where `DueDate` is supported and the
  checkbox where `Completion` is; `TaskChangeService` refuses a change the source did not declare, so a stale UI cannot
  queue one. Existing providers are unchanged.

## Jira's API

One call, `PUT {site}/rest/api/3/issue/{issueId}`, answered `204 No Content`:

| Action | Body |
| --- | --- |
| Set due date | `{"fields":{"duedate":"2026-12-20"}}` |
| Clear due date | `{"fields":{"duedate":null}}` |

- **Day only.** Jira has dates, not times. A due with a time (a re-date carried over from another provider's task, or a
  picker with a time) is sent as its own calendar day in the zone it carries.
- **Explicit null.** Clearing needs a real `null`, so the body is written by hand rather than from an object that skips empty values.
- **The id.** The numeric issue id the provider already stores as the item id; it is checked to be digits only before it
  goes into the address.
- **Replies.** `404` is "not found" (Jira also answers 404 for an issue the user cannot see), which the app shows as gone.
  `400` (the field is not editable on this issue type or screen) and `403` (no Edit permission) fail **that change**
  with a plain message and leave the source working; they are not treated as a bad token. `401` is an authentication
  failure as for reads, `429` and `5xx` are retried later with `Retry-After`.
- **No version check.** Issue edits are last-write-wins, like Todoist; the interface carries no base version for tasks.
- **Security as for reads.** Credentials only go to the configured https host, redirects are not followed, the request
  times out after 30 seconds, and no message or diagnostic includes the token, the email, the address or Jira's reply body
  (which can hold issue text).
- **After a write** the remembered search reply (kept for two minutes) is dropped, so the next sync sees the change.

## Not in this slice

Completing or transitioning issues, Microsoft To Do and Outlook, CalDAV, repeating events, and any
creating, editing or deleting. GitHub has no due dates and stays read-only.

## Unverified

Built from Atlassian's documentation and fakes only. To check on a live site:

- That `PUT /rest/api/3/issue/{id}` with `duedate` answers 204 and the date shows in Jira, and `null` clears it.
- What a project answers when Due date is not on the issue's edit screen (the app assumes 400).
- What Jira answers for an issue the account may see but not edit (the app assumes 403), and that a 403 here does not
  lock the whole source in the app.
- Whether Jira Cloud's per-user time zone shifts a date-only `duedate` (it should not).

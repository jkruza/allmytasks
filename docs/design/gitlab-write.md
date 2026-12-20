# GitLab write support: issue due dates

Fourth slice of [write support](write-support.md), tracked in [#181](https://github.com/jkruza/allmytasks/issues/181)
(part of [#75](https://github.com/jkruza/allmytasks/issues/75)). **Status: built as an opt-in preview; not yet tried
on a live GitLab instance.** The provider itself is described in [gitlab-provider.md](gitlab-provider.md); this slice
follows [jira-write.md](jira-write.md), which left GitLab for later.

## What it does

One action on GitLab **issues**: **change or clear the due date.**

Not offered: closing or reopening an issue (like Jira, a workflow decision), and anything else (titles, labels,
assignees, comments, creating). **Merge requests** have no due date in GitLab; the app shows their milestone's date. A
re-date of a merge request therefore fails that one change with a plain message ("has no due date of its own"). The picker
is offered per list, and a GitLab list holds both issues and merge requests of a project, so the app cannot hide it on
merge requests alone; hiding it per task is a possible refinement.

## How it works

- **Opt-in, own switch.** Per-source `allowChanges`, "Allow All My Tasks to change due dates in GitLab (preview)", off by
  default. Off, the source is exactly as before and no write code is reachable.
- **Token scope.** Reading needs `read_api`; writing needs the **`api`** scope, so a user who turns the switch on must use
  a token with `api`. The setup help says so. With a `read_api` token GitLab answers 403 and the change fails with a message
  naming the scope; the source keeps working for reads.
- **Writable lists.** With the switch on, every project list is writable. The source implements `IWritableTaskSource`
  with `SupportedChanges = DueDate`, so the app shows the date picker and no checkbox (the mechanism added for Jira).
- **Same write path as the other providers:** local first through the pending-changes queue; shown at once, kept across
  restarts, delivered on the next sync, shown as failed if GitLab refuses it; Retry, Discard and one level of Undo.

## GitLab's API

`PUT {base}/api/v4/projects/{projectId}/issues/{iid}` with a JSON body, answered `200` with the issue.

| Action | Body |
| --- | --- |
| Set due date | `{"due_date":"2026-12-20"}` |
| Clear due date | `{"due_date":""}` |

- **The iid.** The app stores the instance-wide issue `id` (the `iid` is only unique per project), but this endpoint is
  addressed by `iid`. So a write first reads the project's issues assigned to the user and open
  (`GET /projects/{projectId}/issues?scope=assigned_to_me&state=opened`, paged) and takes the `iid` of the one whose `id`
  matches. If it is not there (closed, unassigned, deleted) the change is reported as "not found", like a vanished task.
  Stored item ids are not changed, so existing data and pending changes stay valid.
- **Day only.** GitLab has dates, not times. A due with a time is sent as its own calendar day in the zone it carries.
- **Clearing** sends an empty string, which is how GitLab's form and API clear the field.
- **Ids in the address** are checked to be digits only (project and issue) before they go into it.
- **Replies.** `404` is "not found". `403` (token without `api`, or no permission to edit the issue), `400` and `422` fail
  **that change** with a plain message and leave the source working; they are not treated as a bad token. `401` is an
  authentication failure as for reads; `429` and `5xx` are retried later with `Retry-After`. On reads a 403 is still treated
  as a rejected token, as before.
- **Lookup failures.** A `404` on the project's issue list (project deleted or no longer visible) is "not found", like a 404 on the `PUT`. A `403` there (for example issues disabled in the project) fails that change only, not the whole source.
- **No version check.** Issue edits are last-write-wins, as for Todoist and Jira.
- **Security as for reads.** The token only goes to the configured https host in the `PRIVATE-TOKEN` header, redirects are not
  followed, the request times out after 30 seconds, and no message or diagnostic includes the token, the address or
  GitLab's reply body (which can hold issue text).
- **After a write** the remembered lists (kept for two minutes) are dropped, so the next sync sees the change.

## Not in this slice

Closing or reopening issues, merge request or milestone dates, To-Do items, Microsoft To Do and Outlook, CalDAV,
repeating events, creating, editing or deleting. GitHub has no due dates and stays read-only.

## Unverified

Built from GitLab's documentation and fakes only. To check on a live instance (gitlab.com and a self-managed one):

- That the `PUT` with `due_date` answers 200 and the date shows in GitLab, and that an **empty string clears it** (the
  documentation only shows setting it).
- That a token with only `read_api` is answered 403 on the `PUT`, and that this does not lock the source for reads.
- That the project issues list with `scope=assigned_to_me` returns the issue (also on older self-managed versions) and its
  `id` equals the one the global list gave.
- What GitLab answers for an issue the user may see but not edit (the app assumes 403), and for a confidential issue.

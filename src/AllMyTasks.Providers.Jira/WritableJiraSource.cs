using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using AllMyTasks.Core.Tasks;
using Microsoft.Extensions.Logging;

namespace AllMyTasks.Providers.Jira;

/// <summary>
/// A Jira site the user allowed the app to change: the due date of an issue can be set or cleared. Created instead of
/// <see cref="JiraSource"/> only when the source's <c>allowChanges</c> switch is on. Completing an issue is a workflow
/// transition that differs per project, so it is not offered.
/// </summary>
internal sealed class WritableJiraSource(
    string id,
    string displayName,
    JiraClient client,
    Uri site,
    ILogger? logger = null,
    TimeProvider? timeProvider = null)
    : JiraSource(id, displayName, client, site, logger, timeProvider, allowChanges: true), IWritableTaskSource
{
    public TaskChangeKinds SupportedChanges => TaskChangeKinds.DueDate;

    public Task<WriteResult> CompleteAsync(ItemKey key, Guid changeId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Jira issues cannot be completed from the app.");

    public Task<WriteResult> ReopenAsync(ItemKey key, Guid changeId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("Jira issues cannot be reopened from the app.");

    public async Task<WriteResult> SetDueAsync(ItemKey key, TaskDue? due, Guid changeId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.SourceId != Id)
        {
            throw new SourceException("The task belongs to another source.");
        }

        // Jira has dates, not times. A due with a time is sent as its own calendar day.
        DateOnly? day = due switch
        {
            null => null,
            DueDate d => d.Date,
            DueDateTime t => DateOnly.FromDateTime(t.At.DateTime),
            _ => throw new ArgumentException("Unknown due kind.", nameof(due)),
        };

        try
        {
            var found = await Client.SetDueDateAsync(key.ItemId, day, cancellationToken).ConfigureAwait(false);
            return new WriteResult(found ? WriteOutcome.Applied : WriteOutcome.NotFound);
        }
        finally
        {
            // Whatever happened, the issue may have changed, so the remembered search is out of date.
            ForgetReplies();
        }
    }
}

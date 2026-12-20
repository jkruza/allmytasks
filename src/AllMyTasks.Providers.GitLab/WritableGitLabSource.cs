using System.Globalization;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using AllMyTasks.Core.Tasks;
using Microsoft.Extensions.Logging;

namespace AllMyTasks.Providers.GitLab;

/// <summary>
/// A GitLab account the user allowed the app to change: the due date of an issue can be set or cleared. Created instead of
/// <see cref="GitLabSource"/> only when the source's <c>allowChanges</c> switch is on. Closing an issue is not offered, and
/// merge requests have no due date of their own (the app shows their milestone's), so a re-date of one fails that change.
/// </summary>
internal sealed class WritableGitLabSource(
    string id,
    string displayName,
    GitLabClient client,
    ILogger? logger = null,
    TimeProvider? timeProvider = null)
    : GitLabSource(id, displayName, client, logger, timeProvider, allowChanges: true), IWritableTaskSource
{
    private const string _issuePrefix = "issue-";

    public TaskChangeKinds SupportedChanges => TaskChangeKinds.DueDate;

    public Task<WriteResult> CompleteAsync(ItemKey key, Guid changeId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("GitLab issues cannot be completed from the app.");

    public Task<WriteResult> ReopenAsync(ItemKey key, Guid changeId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("GitLab issues cannot be reopened from the app.");

    public async Task<WriteResult> SetDueAsync(ItemKey key, TaskDue? due, Guid changeId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.SourceId != Id)
        {
            throw new SourceException("The task belongs to another source.");
        }

        if (key.ItemId.StartsWith("mr-", StringComparison.Ordinal))
        {
            throw new SourceException("A GitLab merge request has no due date of its own. Its date comes from the milestone.");
        }

        if (!key.ItemId.StartsWith(_issuePrefix, StringComparison.Ordinal))
        {
            throw new SourceDataException("The item id is not one GitLab would accept.") { Diagnostics = "Item id is neither an issue nor a merge request" };
        }

        if (!long.TryParse(key.ItemId.AsSpan(_issuePrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var issueId) || issueId <= 0)
        {
            throw new SourceDataException("The issue id is not one GitLab would accept.") { Diagnostics = "Issue id is not numeric" };
        }

        // GitLab has dates, not times. A due with a time is sent as its own calendar day.
        DateOnly? day = due switch
        {
            null => null,
            DueDate d => d.Date,
            DueDateTime t => DateOnly.FromDateTime(t.At.DateTime),
            _ => throw new ArgumentException("Unknown due kind.", nameof(due)),
        };

        try
        {
            var found = await Client.SetIssueDueDateAsync(key.CollectionId, issueId, day, cancellationToken).ConfigureAwait(false);
            return new WriteResult(found ? WriteOutcome.Applied : WriteOutcome.NotFound);
        }
        finally
        {
            // Whatever happened, the issue may have changed, so the remembered lists are out of date.
            ForgetReplies();
        }
    }
}

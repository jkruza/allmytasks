using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using AllMyTasks.Core.Storage;
using AllMyTasks.Core.Sync;
using AllMyTasks.Core.Tasks;

namespace AllMyTasks.Core.Changes;

/// <summary>Raised when the queue changed. <see cref="NeedsPush"/> is true when a source should sync to send it.</summary>
public sealed class TaskChangeEventArgs(string sourceId, bool needsPush) : EventArgs
{
    public string SourceId { get; } = sourceId;

    public bool NeedsPush { get; } = needsPush;
}

/// <summary>What the views need to know about changes: which tasks can be changed and which changes are waiting.</summary>
/// <param name="pending">All queued and failed changes.</param>
/// <param name="writable">The collections whose items can be changed in some way.</param>
/// <param name="withoutCompletion">The writable task lists whose source cannot complete tasks (it can only change due dates).</param>
public sealed class TaskChangeSnapshot(
    IReadOnlyList<PendingChange> pending,
    IReadOnlySet<(string SourceId, string CollectionId)> writable,
    IReadOnlySet<(string SourceId, string CollectionId)>? withoutCompletion = null)
{
    public static TaskChangeSnapshot Empty { get; } = new([], new HashSet<(string, string)>());

    public IReadOnlyList<PendingChange> Pending { get; } = pending;

    /// <summary>Whether items in the key's collection can be changed from the app: tasks completed and reopened, events moved.</summary>
    public bool CanChange(ItemKey key) =>
        writable.Contains((key.SourceId, key.CollectionId)) && withoutCompletion?.Contains((key.SourceId, key.CollectionId)) != true;

    /// <summary>Whether the due date of a task in the key's list can be changed from the app, even where it cannot be completed.</summary>
    public bool CanChangeDue(ItemKey key) => writable.Contains((key.SourceId, key.CollectionId));

    public PendingChange? PendingFor(ItemKey key) => Pending.LastOrDefault(c => c.Key == key);

    /// <summary>Changes waiting to be sent (not the failed ones).</summary>
    public int QueuedCount => Pending.Count(c => c.State == PendingState.Queued);

    public int FailedCount => Pending.Count(c => c.State == PendingState.Failed);
}

/// <summary>Complete and reopen tasks, change their due date, and move events. Changes show at once and are sent to the source on its next sync.</summary>
public interface ITaskChangeService
{
    event EventHandler<TaskChangeEventArgs>? Changed;

    Task<TaskChangeSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);

    /// <summary>Queues completing the task. Throws <see cref="InvalidOperationException"/> if its source does not allow changes.</summary>
    Task CompleteAsync(ItemKey key, CancellationToken cancellationToken = default);

    /// <summary>Queues reopening the task. Throws <see cref="InvalidOperationException"/> if its source does not allow changes.</summary>
    Task ReopenAsync(ItemKey key, CancellationToken cancellationToken = default);

    /// <summary>Queues setting the due date of a task, or clearing it when <paramref name="due"/> is null. Throws <see cref="InvalidOperationException"/> if its source does not allow changes.</summary>
    Task SetDueAsync(ItemKey key, TaskDue? due, CancellationToken cancellationToken = default);

    /// <summary>
    /// Queues moving an event. <paramref name="seenVersion"/> is <see cref="ChangePayload.VersionOf"/> of the event the user saw.
    /// Throws <see cref="InvalidOperationException"/> if its source does not allow changes.
    /// </summary>
    Task RescheduleAsync(ItemKey key, EventTime newTime, string? seenVersion, CancellationToken cancellationToken = default);

    /// <summary>Gives up a change; the item shows what the source last said.</summary>
    Task DiscardAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>Queues a failed change again.</summary>
    Task RetryAsync(Guid id, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="ITaskChangeService"/>
public sealed class TaskChangeService(IPendingChangeStore store, ISourceRepository repository, ISourceProvider sources, TimeProvider clock) : ITaskChangeService, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public event EventHandler<TaskChangeEventArgs>? Changed;

    public async Task<TaskChangeSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var pending = await store.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var writable = new HashSet<(string, string)>();
        var withoutCompletion = new HashSet<(string, string)>();
        var collections = await repository.GetCollectionsAsync(cancellationToken).ConfigureAwait(false);
        foreach (var source in await repository.GetSourcesAsync(cancellationToken).ConfigureAwait(false))
        {
            var instance = await TryGetAsync(source, cancellationToken).ConfigureAwait(false);
            foreach (var collection in collections.Where(c => c.SourceId == source.Id && !c.IsReadOnly && CanWrite(instance, c.Kind)))
            {
                writable.Add((source.Id, collection.Id));
                if (collection.Kind == CollectionKind.TaskList && !CanWrite(instance, collection.Kind, TaskChangeKinds.Completion))
                {
                    withoutCompletion.Add((source.Id, collection.Id));
                }
            }
        }

        return new TaskChangeSnapshot(pending, writable, withoutCompletion);
    }

    public void Dispose() => _gate.Dispose();

    public Task CompleteAsync(ItemKey key, CancellationToken cancellationToken = default) => EnqueueAsync(key, PendingKind.Complete, null, null, cancellationToken);

    public Task ReopenAsync(ItemKey key, CancellationToken cancellationToken = default) => EnqueueAsync(key, PendingKind.Reopen, null, null, cancellationToken);

    public Task SetDueAsync(ItemKey key, TaskDue? due, CancellationToken cancellationToken = default) =>
        EnqueueAsync(key, PendingKind.SetDue, ChangePayload.EncodeDue(due), null, cancellationToken);

    public Task RescheduleAsync(ItemKey key, EventTime newTime, string? seenVersion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(newTime);
        return EnqueueAsync(key, PendingKind.Reschedule, ChangePayload.EncodeTime(newTime), seenVersion, cancellationToken);
    }

    public async Task DiscardAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var change = (await store.GetAllAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(c => c.Id == id);
            if (change is null)
            {
                return;
            }

            await store.RemoveAsync(id, cancellationToken).ConfigureAwait(false);
            Changed?.Invoke(this, new TaskChangeEventArgs(change.Key.SourceId, needsPush: false));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RetryAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var change = (await store.GetAllAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(c => c.Id == id);
            if (change is null || change.State != PendingState.Failed)
            {
                return;
            }


            // After a conflict the user's value is sent anyway: the version check is dropped.
            await store.SaveAsync(change with { State = PendingState.Queued, Attempts = 0, Error = null, BaseVersion = null }, cancellationToken).ConfigureAwait(false);
            Changed?.Invoke(this, new TaskChangeEventArgs(change.Key.SourceId, needsPush: true));
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnqueueAsync(ItemKey key, PendingKind kind, string? payload, string? baseVersion, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(key);
        var info = (await repository.GetSourcesAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(s => s.Id == key.SourceId);
        var collection = (await repository.GetCollectionsAsync(cancellationToken).ConfigureAwait(false))
            .FirstOrDefault(c => c.SourceId == key.SourceId && c.Id == key.CollectionId);
        var wanted = kind == PendingKind.Reschedule ? CollectionKind.Calendar : CollectionKind.TaskList;
        if (info is null || collection is null or { IsReadOnly: true } || collection.Kind != wanted
            || !CanWrite(await TryGetAsync(info, cancellationToken).ConfigureAwait(false), wanted, NeededChange(kind)))
        {
            throw new InvalidOperationException("This source does not allow changes.");
        }

        var needsPush = true;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var existing = (await store.GetAllAsync(cancellationToken).ConfigureAwait(false)).Where(c => c.Key == key).ToList();
            if (kind is PendingKind.SetDue or PendingKind.Reschedule)
            {
                // The newest value replaces an older one that was not sent yet; the version the user first saw stays,
                // because that is what the source has to be compared with. A failed older one is replaced by a fresh attempt.
                var previous = existing.Where(c => c.Kind == kind).ToList();
                var firstSeen = previous.FirstOrDefault(c => c.State == PendingState.Queued)?.BaseVersion ?? baseVersion;
                foreach (var old in previous)
                {
                    await store.RemoveAsync(old.Id, cancellationToken).ConfigureAwait(false);
                }

                await store.SaveAsync(new PendingChange(Guid.NewGuid(), key, kind, clock.GetUtcNow(), Payload: payload, BaseVersion: firstSeen), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var completion = existing.Where(c => c.Kind is PendingKind.Complete or PendingKind.Reopen).ToList();
                if (completion.Any(c => c.Kind == kind && c.State == PendingState.Queued))
                {
                    return;
                }

                // The opposite change is cancelled by this one, so tick then untick sends nothing (the source never saw the
                // first one, even if it failed). A failed change of the same kind is replaced by a fresh attempt.
                foreach (var old in completion)
                {
                    await store.RemoveAsync(old.Id, cancellationToken).ConfigureAwait(false);
                }

                if (completion.Any(c => c.Kind != kind))
                {
                    needsPush = false;
                }
                else
                {
                    await store.SaveAsync(new PendingChange(Guid.NewGuid(), key, kind, clock.GetUtcNow()), cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, new TaskChangeEventArgs(key.SourceId, needsPush));
    }

    private static TaskChangeKinds NeededChange(PendingKind kind) => kind == PendingKind.SetDue ? TaskChangeKinds.DueDate : TaskChangeKinds.Completion;

    private static bool CanWrite(ISource? source, CollectionKind kind, TaskChangeKinds needed = TaskChangeKinds.None) => kind switch
    {
        CollectionKind.TaskList => source is IWritableTaskSource writable && (writable.SupportedChanges & needed) == needed,
        CollectionKind.Calendar => source is IWritableCalendarSource,
        _ => false,
    };

    private async Task<ISource?> TryGetAsync(SourceInfo info, CancellationToken cancellationToken)
    {
        try
        {
            return await sources.GetAsync(info, cancellationToken).ConfigureAwait(false);
        }
        catch (SourceException)
        {
            // A source this build cannot create (unknown kind) is simply not writable.
            return null;
        }
    }
}

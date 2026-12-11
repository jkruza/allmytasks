using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Changes;
using AllMyTasks.Core.Diagnostics;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using AllMyTasks.Core.Storage;
using AllMyTasks.Core.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AllMyTasks.Core.Sync;

/// <summary>Tuning for <see cref="SyncEngine"/>.</summary>
/// <param name="MaxParallelSources">How many sources sync at once.</param>
/// <param name="EmptySnapshotGuardThreshold">
/// An unconfirmed empty full snapshot is refused when the collection already holds at least this many items.
/// </param>
public sealed record SyncOptions(int MaxParallelSources = 4, int EmptySnapshotGuardThreshold = 5);

/// <summary>
/// Pulls changes from every source into the local store and keeps per-source status. Providers never see the
/// store; the engine never sees provider wire formats.
/// </summary>
public sealed partial class SyncEngine(
    IItemStore store,
    ISourceRepository repository,
    ISourceProvider sources,
    TimeProvider clock,
    SyncOptions? options = null,
    ILogger? logger = null,
    IPendingChangeStore? pendingChanges = null) : IDisposable
{
    private readonly ILogger _logger = logger ?? NullLogger.Instance;
    private readonly SyncOptions _options = options ?? new SyncOptions();
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Task> _running = [];
    private readonly Dictionary<string, SourceStatus> _statuses = [];
    private readonly Dictionary<string, SyncAttempt> _attempts = [];
    private readonly SemaphoreSlim _parallel = new(Math.Max(1, (options ?? new SyncOptions()).MaxParallelSources));
    private readonly CancellationTokenSource _stopping = new();
    private bool _loaded;

    /// <summary>Raised after a source's cached data changed, including when a source is removed (from any thread).</summary>
    public event EventHandler<SourceSyncedEventArgs>? SourceSynced;

    /// <summary>Raised whenever a source's status changes (from any thread).</summary>
    public event EventHandler<SourceStatus>? StatusChanged;

    /// <summary>True while any source is syncing.</summary>
    public bool IsSyncing
    {
        get
        {
            lock (_gate)
            {
                return _running.Count > 0;
            }
        }
    }

    /// <summary>The current status of each known source, loading the last persisted ones on first use.</summary>
    public async Task<IReadOnlyList<SourceStatus>> GetStatusesAsync(CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        var infos = await repository.GetSourcesAsync(cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            return [.. infos.Select(i => _statuses.TryGetValue(i.Id, out var s) ? s : SourceStatus.NewFor(i.Id))];
        }
    }

    /// <summary>
    /// Facts about the last sync of a source in this run (when, how long, which kind of sync, what kind of failure).
    /// Null before the first sync after start-up. Kept in memory only; see docs/design/source-diagnostics.md.
    /// </summary>
    public SyncAttempt? GetLastAttempt(string sourceId)
    {
        lock (_gate)
        {
            return _attempts.GetValueOrDefault(sourceId);
        }
    }

    /// <summary>Syncs every source, up to the parallel limit.</summary>
    public async Task SyncAllAsync(CancellationToken cancellationToken = default)
    {
        var infos = await repository.GetSourcesAsync(cancellationToken).ConfigureAwait(false);
        await Task.WhenAll(infos.Select(i => SyncSourceAsync(i.Id, cancellationToken))).ConfigureAwait(false);
    }

    /// <summary>
    /// Syncs one source. If it is already syncing, joins that sync instead of starting another. Failures are
    /// recorded in the source's status, not thrown; only cancellation propagates.
    /// </summary>
    public Task SyncSourceAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        TaskCompletionSource completion;
        lock (_gate)
        {
            if (_running.TryGetValue(sourceId, out var running))
            {
                return running;
            }

            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _running[sourceId] = completion.Task;
        }

        _ = RunExclusiveAsync(sourceId, completion, cancellationToken);
        return completion.Task;
    }

    /// <summary>
    /// Call after the user edited a source: clears "needs attention" and the backoff so it can sync again
    /// straight away.
    /// </summary>
    public async Task ResetAttentionAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        SourceStatus updated;
        lock (_gate)
        {
            var current = _statuses.TryGetValue(sourceId, out var s) ? s : SourceStatus.NewFor(sourceId);
            updated = current with { Kind = current.LastSyncedAt is null ? SourceStatusKind.New : SourceStatusKind.Ok, ConsecutiveFailures = 0, NextRetryAt = null, LastError = null, LastErrorDetail = null };
            _statuses[sourceId] = updated;
        }

        await repository.SaveSourceStatusAsync(updated, cancellationToken).ConfigureAwait(false);
        StatusChanged?.Invoke(this, updated);
    }

    /// <summary>
    /// Cancels syncs that are still running. The semaphore and the token source are left for the garbage collector
    /// on purpose: a sync that is winding down still releases the semaphore, and releasing a disposed one throws.
    /// </summary>
    public void Dispose() => _stopping.Cancel();

    /// <summary>
    /// Forgets a source that was removed and raises <see cref="SourceSynced"/>, because its cached items are gone
    /// and the open views need to re-query without waiting for a sync.
    /// </summary>
    public void Forget(string sourceId)
    {
        lock (_gate)
        {
            _statuses.Remove(sourceId);
            _attempts.Remove(sourceId);
        }

        SourceSynced?.Invoke(this, new SourceSyncedEventArgs(sourceId));
    }

    private async Task RunExclusiveAsync(string sourceId, TaskCompletionSource completion, CancellationToken cancellationToken)
    {
        Exception? failure = null;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopping.Token);
            var token = linked.Token;
            await _parallel.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await SyncCoreAsync(sourceId, token).ConfigureAwait(false);
            }
            finally
            {
                _parallel.Release();
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        // Unregister before completing, so a caller that awaits this sync and immediately starts another gets a new one.
        lock (_gate)
        {
            _running.Remove(sourceId);
        }

        if (failure is OperationCanceledException)
        {
            completion.SetCanceled(CancellationToken.None);
        }
        else if (failure is not null)
        {
            completion.SetException(failure);
        }
        else
        {
            completion.SetResult();
        }
    }

    private async Task SyncCoreAsync(string sourceId, CancellationToken cancellationToken)
    {
        await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
        var info = (await repository.GetSourcesAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(s => s.Id == sourceId);
        if (info is null)
        {
            return;
        }

        var previous = Current(sourceId);
        var shortId = SourceDiagnosticsService.ShortId(sourceId);
        LogSyncStarted(_logger, shortId, info.Kind);

        await SetStatusAsync(previous with { Kind = SourceStatusKind.Syncing }, persist: false, cancellationToken).ConfigureAwait(false);

        var skipped = 0;
        string? warning = null;
        var changed = false;
        var full = 0;
        var delta = 0;
        var startedAt = clock.GetUtcNow();
        var startStamp = clock.GetTimestamp();
        try
        {
            var source = await sources.GetAsync(info, cancellationToken).ConfigureAwait(false);

            // The user's changes go first, so the pull that follows brings their effect.
            var pushed = await PushPendingAsync(source, sourceId, cancellationToken).ConfigureAwait(false);
            warning = pushed.Warning;
            changed = pushed.Changed;

            var offered = await source.GetCollectionsAsync(cancellationToken).ConfigureAwait(false);
            await repository.SaveCollectionsAsync(info, offered, cancellationToken).ConfigureAwait(false);

            // Read back what was saved: it carries the user's visibility choice. Hidden collections are not synced.
            var collections = (await repository.GetCollectionsAsync(cancellationToken).ConfigureAwait(false))
                .Where(c => c.SourceId == sourceId && c.IsVisible);
            foreach (var collection in collections)
            {
                var outcome = await SyncCollectionAsync(source, collection, cancellationToken).ConfigureAwait(false);
                skipped += outcome.Skipped;
                warning ??= outcome.Warning;
                changed |= outcome.Changed;
                var strategy = outcome.Full is null ? "skipped" : outcome.Full == true ? "full" : "delta";
                LogCollectionSynced(_logger, shortId, collection.Kind, strategy, outcome.Skipped);

                full += outcome.Full == true ? 1 : 0;
                delta += outcome.Full == false ? 1 : 0;
            }

            var now = clock.GetUtcNow();
            Record(sourceId, startedAt, startStamp, ErrorCategory.None, full, delta);
            await SetStatusAsync(
                new SourceStatus(sourceId, SourceStatusKind.Ok, now, null, warning, skipped, 0, null),
                persist: true,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await SetStatusAsync(previous, persist: false, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (SourceAuthException ex)
        {
            // Retrying with the same credentials would only get the account locked. Wait for the user.
            const string Error = "The server rejected the credentials.";
            var detail = DetailFor(ex);
            Record(sourceId, startedAt, startStamp, ErrorCategory.Authentication, full, delta);
            LogSyncFailed(_logger, sourceId, info.Kind, Error, DiagnosticText.Describe(ex, includeMessage: true), detail);
            await SetStatusAsync(
                previous with { Kind = SourceStatusKind.NeedsAttention, LastError = Error, LastErrorDetail = detail, NextRetryAt = null },
                persist: true,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (SourceUnavailableException ex)
        {
            const string Error = "The server could not be reached.";
            Record(sourceId, startedAt, startStamp, ex.RetryAfter is null ? ErrorCategory.Offline : ErrorCategory.RateLimit, full, delta);
            LogSyncFailed(_logger, sourceId, info.Kind, Error, DiagnosticText.Describe(ex, includeMessage: true), DetailFor(ex));
            await FailAsync(previous, SourceStatusKind.Offline, Error, DetailFor(ex), ex.RetryAfter).ConfigureAwait(false);
        }
        catch (SourceException ex)
        {
            var error = Describe(ex);
            Record(sourceId, startedAt, startStamp, ErrorCategory.ServerError, full, delta);
            LogSyncFailed(_logger, sourceId, info.Kind, error, DiagnosticText.Describe(ex, includeMessage: true), DetailFor(ex));
            await FailAsync(previous, SourceStatusKind.Error, error, DetailFor(ex)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A provider that breaks its contract (throws something else) must not take the app down or stop the
            // other sources. The message is kept out of the status (it may contain private details); the type and
            // the first stack frames are shown, and the local log gets the message with addresses removed.
            const string Error = "The sync failed unexpectedly.";
            Record(sourceId, startedAt, startStamp, ErrorCategory.Unexpected, full, delta);
            LogSyncFailed(_logger, sourceId, info.Kind, Error, DiagnosticText.Describe(ex, includeMessage: true), string.Empty);
            await FailAsync(previous, SourceStatusKind.Error, Error, DiagnosticText.Describe(ex, includeMessage: false)).ConfigureAwait(false);
        }
        finally
        {
            if (changed)
            {
                SourceSynced?.Invoke(this, new SourceSyncedEventArgs(sourceId));
            }
        }
    }

    /// <summary>
    /// Sends the queued changes of one source in the order the user made them. A source that is unreachable or rejects
    /// the credentials stops the sync (the changes stay queued and the normal failure handling applies); a change the
    /// source refuses for good is marked failed and the rest go on.
    /// </summary>
    private async Task<(string? Warning, bool Changed)> PushPendingAsync(ISource source, string sourceId, CancellationToken cancellationToken)
    {
        if (pendingChanges is null)
        {
            return (null, false);
        }

        var queued = (await pendingChanges.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .Where(c => c.Key.SourceId == sourceId && c.State == PendingState.Queued)
            .ToList();
        string? warning = null;
        var changed = false;
        foreach (var change in queued)
        {
            var supported = change.Kind == PendingKind.Reschedule ? source is IWritableCalendarSource : source is IWritableTaskSource;
            if (!supported)
            {
                // Changes were switched off after the user made this one.
                await pendingChanges.SaveAsync(change with { State = PendingState.Failed, Error = "Changes are switched off for this source." }, cancellationToken).ConfigureAwait(false);
                changed = true;
                continue;
            }

            try
            {
                var result = await SendAsync(source, change, cancellationToken).ConfigureAwait(false);
                if (result is null)
                {
                    await pendingChanges.SaveAsync(change with { Attempts = change.Attempts + 1, State = PendingState.Failed, Error = "The change could not be read back from storage." }, cancellationToken).ConfigureAwait(false);
                    changed = true;
                    continue;
                }

                await pendingChanges.RemoveAsync(change.Id, cancellationToken).ConfigureAwait(false);
                changed = true;
                if (result.Outcome == WriteOutcome.NotFound)
                {
                    warning ??= "An item you changed no longer exists in the source, so the change was dropped.";
                }
            }
            catch (Exception ex) when (ex is SourceAuthException or SourceUnavailableException)
            {
                await pendingChanges.SaveAsync(change with { Attempts = change.Attempts + 1 }, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            catch (SourceException ex)
            {
                LogChangeFailed(_logger, sourceId, change.Kind, DiagnosticText.Describe(ex, includeMessage: true));
                await pendingChanges.SaveAsync(change with { Attempts = change.Attempts + 1, State = PendingState.Failed, Error = ex.Message }, cancellationToken).ConfigureAwait(false);
                changed = true;
            }
        }

        return (warning, changed);
    }

    private static async Task<WriteResult?> SendAsync(ISource source, PendingChange change, CancellationToken cancellationToken)
    {
        switch (change.Kind)
        {
            case PendingKind.Complete:
                return await ((IWritableTaskSource)source).CompleteAsync(change.Key, change.Id, cancellationToken).ConfigureAwait(false);
            case PendingKind.Reopen:
                return await ((IWritableTaskSource)source).ReopenAsync(change.Key, change.Id, cancellationToken).ConfigureAwait(false);
            case PendingKind.SetDue:
                return ChangePayload.TryDecodeDue(change.Payload, out var due)
                    ? await ((IWritableTaskSource)source).SetDueAsync(change.Key, due, change.Id, cancellationToken).ConfigureAwait(false)
                    : null;
            case PendingKind.Reschedule:
                return ChangePayload.TryDecodeTime(change.Payload, out EventTime? time) && time is not null
                    ? await ((IWritableCalendarSource)source).RescheduleAsync(change.Key, time, change.BaseVersion, change.Id, cancellationToken).ConfigureAwait(false)
                    : null;
            default:
                return null;
        }
    }

    private async Task<(int Skipped, string? Warning, bool Changed, bool? Full)> SyncCollectionAsync(
        ISource source,
        CollectionInfo collection,
        CancellationToken cancellationToken)
    {
        var previous = await repository.GetSyncStateAsync(collection.SourceId, collection.Id, cancellationToken).ConfigureAwait(false);

        if (collection.Kind == CollectionKind.Calendar && source is ICalendarSource calendar)
        {
            var result = await WithExpiryRetryAsync(
                state => calendar.SyncEventsAsync(collection, state, cancellationToken),
                previous).ConfigureAwait(false);
            return await ApplyAsync(
                collection,
                result,
                (r, ct) => store.ApplyAsync(collection.SourceId, collection.Id, r, ct),
                cancellationToken).ConfigureAwait(false);
        }

        if (collection.Kind == CollectionKind.TaskList && source is ITaskSource tasks)
        {
            var result = await WithExpiryRetryAsync(
                state => tasks.SyncTasksAsync(collection, state, cancellationToken),
                previous).ConfigureAwait(false);
            return await ApplyAsync(
                collection,
                result,
                (r, ct) => store.ApplyAsync(collection.SourceId, collection.Id, r, ct),
                cancellationToken).ConfigureAwait(false);
        }

        return (0, null, false, null);
    }

    private static async Task<SyncResult<T>> WithExpiryRetryAsync<T>(Func<SyncState?, Task<SyncResult<T>>> sync, SyncState? previous)
    {
        try
        {
            return await sync(previous).ConfigureAwait(false);
        }
        catch (SyncStateExpiredException) when (previous is not null)
        {
            // The server forgot our token: start over once, then let a second failure surface.
            return await sync(null).ConfigureAwait(false);
        }
    }

    private async Task<(int Skipped, string? Warning, bool Changed, bool? Full)> ApplyAsync<T>(
        CollectionInfo collection,
        SyncResult<T> result,
        Func<SyncResult<T>, CancellationToken, Task> apply,
        CancellationToken cancellationToken)
    {
        if (result.IsFullSnapshot && result.Upserts.Count == 0 && !result.ConfirmedEmpty)
        {
            var existing = await store.CountItemsAsync(collection.SourceId, collection.Id, cancellationToken).ConfigureAwait(false);
            if (existing >= _options.EmptySnapshotGuardThreshold)
            {
                // Likely an error page parsed as "no items". Keep the cache and the old state; say so.
                return (result.Warnings.Count, $"'{collection.DisplayName}' came back empty, so its {existing} cached items were kept.", false, true);
            }
        }

        foreach (var warning in result.Warnings)
        {
            LogItemWarning(_logger, collection.SourceId, collection.Id, warning.ItemId, warning.Message);
        }

        // The cache and the new state are written one after the other: a crash in between only means the next sync
        // repeats the same idempotent changes.
        await apply(result, cancellationToken).ConfigureAwait(false);
        await repository.SaveSyncStateAsync(collection.SourceId, collection.Id, result.NewState, cancellationToken).ConfigureAwait(false);
        var changed = result.IsFullSnapshot || result.Upserts.Count > 0 || result.DeletedItemIds.Count > 0;
        return (result.Warnings.Count, null, changed, result.IsFullSnapshot);
    }

    private async Task FailAsync(SourceStatus previous, SourceStatusKind kind, string message, string? detail, TimeSpan? serverWait = null)
    {
        var failures = previous.ConsecutiveFailures + 1;
        var failed = previous with
        {
            Kind = kind,
            LastError = message,
            LastErrorDetail = detail,
            ConsecutiveFailures = failures,
            NextRetryAt = clock.GetUtcNow() + Backoff.Delay(failures, serverWait),
        };
        await SetStatusAsync(failed, persist: true, CancellationToken.None).ConfigureAwait(false);
    }

    // Only the exception type is described: messages from lower layers may carry URLs or other private details.
    private static string Describe(SourceException ex) => ex switch
    {
        SourceDataException => "The server's response could not be understood.",
        _ => "The sync failed.",
    };

    // What the provider chose to disclose, plus the types of whatever it wrapped. Messages are left out here.
    private static string? DetailFor(SourceException ex)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(ex.Diagnostics))
        {
            parts.Add(ex.Diagnostics);
        }

        for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException)
        {
            parts.Add("Caused by: " + inner.GetType().FullName);
        }

        return parts.Count == 0 ? null : string.Join('\n', parts);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sync of source {SourceId} ({Kind}) failed: {Error}\n{Cause}\n{Detail}")]
    private static partial void LogSyncFailed(ILogger logger, string sourceId, string kind, string error, string cause, string? detail);

    // Verbose (debug) messages use the short generated id and never a name, an address or item text.
    [LoggerMessage(Level = LogLevel.Debug, Message = "Sync of {ShortId} ({Kind}) started")]
    private static partial void LogSyncStarted(ILogger logger, string shortId, string kind);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Sync of {ShortId}: {CollectionKind} collection read as {Strategy}, {Skipped} items skipped")]
    private static partial void LogCollectionSynced(ILogger logger, string shortId, CollectionKind collectionKind, string strategy, int skipped);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Sync of {ShortId} finished: {Category} in {Milliseconds} ms")]
    private static partial void LogSyncFinished(ILogger logger, string shortId, ErrorCategory category, long milliseconds);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Source {SourceId} refused a change ({Kind}): {Cause}")]
    private static partial void LogChangeFailed(ILogger logger, string sourceId, PendingKind kind, string cause);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Source {SourceId}, collection {CollectionId}, item {ItemId}: {Problem}")]
    private static partial void LogItemWarning(ILogger logger, string sourceId, string collectionId, string? itemId, string problem);

    private void Record(string sourceId, DateTimeOffset startedAt, long startStamp, ErrorCategory category, int full, int delta)
    {
        var attempt = new SyncAttempt(startedAt, clock.GetElapsedTime(startStamp), category, full, delta);
        lock (_gate)
        {
            _attempts[sourceId] = attempt;
        }

        var shortId = SourceDiagnosticsService.ShortId(sourceId);
        var milliseconds = (long)attempt.Duration.TotalMilliseconds;
        LogSyncFinished(_logger, shortId, category, milliseconds);
    }

    private SourceStatus Current(string sourceId)
    {
        lock (_gate)
        {
            return _statuses.TryGetValue(sourceId, out var s) ? s : SourceStatus.NewFor(sourceId);
        }
    }

    private async Task SetStatusAsync(SourceStatus status, bool persist, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            _statuses[status.SourceId] = status;
        }

        if (persist)
        {
            await repository.SaveSourceStatusAsync(status, cancellationToken).ConfigureAwait(false);
        }

        StatusChanged?.Invoke(this, status);
    }

    private async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        bool loaded;
        lock (_gate)
        {
            loaded = _loaded;
        }

        if (loaded)
        {
            return;
        }

        var persisted = await repository.GetSourceStatusesAsync(cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            if (_loaded)
            {
                return;
            }

            foreach (var status in persisted)
            {
                // A sync that was running when the app closed is not running now.
                _statuses[status.SourceId] = status.Kind == SourceStatusKind.Syncing ? status with { Kind = SourceStatusKind.Ok } : status;
            }

            _loaded = true;
        }
    }
}

using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Tasks;

namespace AllMyTasks.Core.Providers;

/// <summary>What a provider did with a write.</summary>
public enum WriteOutcome
{
    /// <summary>The change was made.</summary>
    Applied,

    /// <summary>The item already had the requested state; the user's intent is met.</summary>
    AlreadyInState,

    /// <summary>The item no longer exists in the source.</summary>
    NotFound,
}

/// <param name="Outcome">What happened. Failures are not outcomes: they throw a <see cref="SourceException"/>.</param>
public sealed record WriteResult(WriteOutcome Outcome);

/// <summary>The kinds of change a writable task source can make to a task.</summary>
[Flags]
public enum TaskChangeKinds
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Complete and reopen.</summary>
    Completion = 1,

    /// <summary>Set or clear the due date.</summary>
    DueDate = 2,

    /// <summary>Both.</summary>
    All = Completion | DueDate,
}

/// <summary>
/// A task source that can complete and reopen tasks and change their due date. A source that is read-only, or whose
/// owner did not allow changes, does not implement this, and the UI then offers no change for its tasks.
/// </summary>
public interface IWritableTaskSource : ITaskSource
{
    /// <summary>
    /// The changes this source makes. A source that supports only some (Jira can change a due date but not complete an
    /// issue) says so here; the app then offers only those, and the methods of the others are never called.
    /// </summary>
    TaskChangeKinds SupportedChanges => TaskChangeKinds.All;

    /// <summary>Marks the task done. <paramref name="changeId"/> makes a retry of the same change idempotent where the provider supports it.</summary>
    Task<WriteResult> CompleteAsync(ItemKey key, Guid changeId, CancellationToken cancellationToken = default);

    /// <summary>Marks the task open again.</summary>
    Task<WriteResult> ReopenAsync(ItemKey key, Guid changeId, CancellationToken cancellationToken = default);

    /// <summary>Sets the due date of the task, or clears it when <paramref name="due"/> is null. Never called for a repeating task.</summary>
    Task<WriteResult> SetDueAsync(ItemKey key, TaskDue? due, Guid changeId, CancellationToken cancellationToken = default);
}

/// <summary>
/// A calendar source that can move events. A source that is read-only, or whose owner did not allow changes, does not
/// implement this.
/// </summary>
public interface IWritableCalendarSource : ICalendarSource
{
    /// <summary>
    /// Moves the event to <paramref name="newTime"/>. <paramref name="baseVersion"/> is the version of the event the user
    /// saw (see <see cref="Changes.ChangePayload.VersionOf"/>); if the source holds a different one the write is refused
    /// with <see cref="SourceConflictException"/>. Null skips that check.
    /// </summary>
    Task<WriteResult> RescheduleAsync(ItemKey key, EventTime newTime, string? baseVersion, Guid changeId, CancellationToken cancellationToken = default);
}

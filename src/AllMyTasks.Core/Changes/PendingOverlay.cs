using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Tasks;

namespace AllMyTasks.Core.Changes;

/// <summary>
/// Shows cached tasks as the user left them: pending changes are applied on top of what the last sync brought, so a
/// sync that returns before a change was sent does not flip a checkbox back.
/// </summary>
public static class PendingOverlay
{
    public static IReadOnlyList<TaskItem> Apply(IReadOnlyList<TaskItem> tasks, IReadOnlyList<PendingChange> changes)
    {
        Guard.NotNull(tasks);
        Guard.NotNull(changes);
        if (changes.Count == 0 || tasks.Count == 0)
        {
            return tasks;
        }

        // The newest completion change per task wins. The service keeps at most one, so this only guards against a stale queue.
        var latest = changes
            .Where(c => c.Kind is PendingKind.Complete or PendingKind.Reopen)
            .GroupBy(c => c.Key)
            .ToDictionary(g => g.Key, g => g.MaxBy(c => c.CreatedAt)!);
        var dues = new Dictionary<ItemKey, TaskDue?>();
        foreach (var change in changes.Where(c => c.Kind == PendingKind.SetDue).OrderBy(c => c.CreatedAt))
        {
            if (ChangePayload.TryDecodeDue(change.Payload, out var due))
            {
                dues[change.Key] = due;
            }
        }

        var children = tasks.Where(t => t.ParentKey is not null).ToLookup(t => t.ParentKey!);
        var completed = new HashSet<ItemKey>();
        var reopened = new HashSet<ItemKey>();
        foreach (var change in latest.Values)
        {
            if (change.Kind == PendingKind.Reopen)
            {
                reopened.Add(change.Key);
                continue;
            }

            // Completing a parent completes its subtasks, as the source does.
            var pending = new Stack<ItemKey>([change.Key]);
            while (pending.Count > 0)
            {
                var key = pending.Pop();
                if (completed.Add(key))
                {
                    foreach (var child in children[key])
                    {
                        pending.Push(child.Key);
                    }
                }
            }
        }

        return
        [
            .. tasks.Select(t =>
            {
                var shown = t switch
                {
                    _ when reopened.Contains(t.Key) && t.IsCompleted => t with { Status = TaskItemStatus.Open, CompletedAt = null },
                    _ when completed.Contains(t.Key) && t.IsOpen => t with { Status = TaskItemStatus.Completed },
                    _ => t,
                };
                return dues.TryGetValue(t.Key, out var due) ? shown with { Due = due } : shown;
            }),
        ];
    }

    /// <summary>Shows events with their pending moves applied.</summary>
    public static IReadOnlyList<CalendarEvent> Apply(IReadOnlyList<CalendarEvent> events, IReadOnlyList<PendingChange> changes)
    {
        Guard.NotNull(events);
        Guard.NotNull(changes);
        var moves = new Dictionary<ItemKey, EventTime>();
        foreach (var change in changes.Where(c => c.Kind == PendingKind.Reschedule).OrderBy(c => c.CreatedAt))
        {
            if (ChangePayload.TryDecodeTime(change.Payload, out EventTime? time) && time is not null)
            {
                moves[change.Key] = time;
            }
        }

        if (moves.Count == 0)
        {
            return events;
        }

        var shown = events.Select(e => moves.TryGetValue(e.Key, out var time) ? e with { Time = time } : e).ToList();

        // One occurrence of a series that was moved but is not an exception in the cache yet: show it as the exception it will become.
        var known = events.Select(e => e.Key).ToHashSet();
        foreach (var (key, time) in moves.Where(m => m.Key.IsOverride && !known.Contains(m.Key)))
        {
            if (events.FirstOrDefault(e => e.Key == key.Master && e.Recurrence is not null) is { } master)
            {
                shown.Add(master with { Key = key, Time = time, Recurrence = null });
            }
        }

        return shown;
    }
}

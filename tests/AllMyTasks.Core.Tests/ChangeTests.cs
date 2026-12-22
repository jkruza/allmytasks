using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Changes;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using AllMyTasks.Core.Storage;
using AllMyTasks.Core.Sync;
using AllMyTasks.Core.Tasks;
using AllMyTasks.Core.Views;

namespace AllMyTasks.Core.Tests;

/// <summary>A task source that records writes and answers them as each test scripts.</summary>
internal sealed class WritableSource(string id, params CollectionInfo[] collections) : ISource, IWritableTaskSource
{
    public string Id { get; } = id;

    public string Kind => "writable";

    public string DisplayName => "Writable";

    public List<string> Log { get; } = [];

    public TaskChangeKinds Supported { get; set; } = TaskChangeKinds.All;

    public TaskChangeKinds SupportedChanges => Supported;

    public Func<PendingKind, ItemKey, WriteResult> OnWrite { get; set; } = (_, _) => new WriteResult(WriteOutcome.Applied);

    public Func<SyncState?, SyncResult<TaskItem>> OnSync { get; set; } = _ => SyncResult.Snapshot<TaskItem>([], new SyncState("t"), confirmedEmpty: true);

    public Task<IReadOnlyList<CollectionInfo>> GetCollectionsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CollectionInfo>>(collections);

    public Task<SyncResult<TaskItem>> SyncTasksAsync(CollectionInfo collection, SyncState? previous, CancellationToken cancellationToken = default)
    {
        Log.Add("sync");
        return Task.FromResult(OnSync(previous));
    }

    public Task<WriteResult> CompleteAsync(ItemKey key, Guid changeId, CancellationToken cancellationToken = default) => Write(PendingKind.Complete, key);

    public Task<WriteResult> ReopenAsync(ItemKey key, Guid changeId, CancellationToken cancellationToken = default) => Write(PendingKind.Reopen, key);

    public Task<WriteResult> SetDueAsync(ItemKey key, TaskDue? due, Guid changeId, CancellationToken cancellationToken = default)
    {
        Log.Add($"SetDue {key.ItemId} {ChangePayload.EncodeDue(due)}");
        return Task.FromResult(OnWrite(PendingKind.SetDue, key));
    }

    private Task<WriteResult> Write(PendingKind kind, ItemKey key)
    {
        Log.Add($"{kind} {key.ItemId}");
        return Task.FromResult(OnWrite(kind, key));
    }
}

/// <summary>A calendar source that records moves and answers them as each test scripts.</summary>
internal sealed class MovableCalendar(string id, params CollectionInfo[] collections) : ICalendarSource, IWritableCalendarSource
{
    public string Id { get; } = id;

    public string Kind => "movable";

    public string DisplayName => "Movable";

    public List<string> Log { get; } = [];

    public Func<string?, WriteResult> OnMove { get; set; } = _ => new WriteResult(WriteOutcome.Applied);

    public Task<IReadOnlyList<CollectionInfo>> GetCollectionsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<CollectionInfo>>(collections);

    public Task<SyncResult<CalendarEvent>> SyncEventsAsync(CollectionInfo collection, SyncState? previous, CancellationToken cancellationToken = default)
    {
        Log.Add("sync");
        return Task.FromResult(SyncResult.Snapshot<CalendarEvent>([], new SyncState("t"), confirmedEmpty: true));
    }

    public Task<WriteResult> RescheduleAsync(ItemKey key, EventTime newTime, string? baseVersion, Guid changeId, CancellationToken cancellationToken = default)
    {
        Log.Add($"Move {key.ItemId} {ChangePayload.EncodeTime(newTime)} base={baseVersion}");
        return Task.FromResult(OnMove(baseVersion));
    }
}

public class ChangeTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset T0 = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);

    private static ItemKey K(string id, string source = "s") => new(source, "list", id);

    private static TaskItem Task(string id, TaskItemStatus status = TaskItemStatus.Open, string? parent = null, string source = "s") =>
        new(K(id, source), "Task " + id, Status: status, ParentKey: parent is null ? null : K(parent, source));

    private static PendingChange Change(string id, PendingKind kind, int seconds = 0, PendingState state = PendingState.Queued) =>
        new(Guid.NewGuid(), K(id), kind, T0.AddSeconds(seconds), State: state);

    // ---- PendingOverlay ----

    [Fact]
    public void Overlay_completes_a_task_and_its_subtasks_but_not_others()
    {
        var tasks = new[] { Task("p"), Task("c1", parent: "p"), Task("c2", parent: "c1"), Task("other") };

        var shown = PendingOverlay.Apply(tasks, [Change("p", PendingKind.Complete)]).ToDictionary(t => t.Key.ItemId);

        Assert.True(shown["p"].IsCompleted);
        Assert.True(shown["c1"].IsCompleted);
        Assert.True(shown["c2"].IsCompleted);
        Assert.True(shown["other"].IsOpen);
    }

    [Fact]
    public void Overlay_reopens_a_completed_task_without_touching_its_subtasks()
    {
        var tasks = new[] { Task("p", TaskItemStatus.Completed), Task("c", TaskItemStatus.Completed, parent: "p") };

        var shown = PendingOverlay.Apply(tasks, [Change("p", PendingKind.Reopen)]).ToDictionary(t => t.Key.ItemId);

        Assert.True(shown["p"].IsOpen);
        Assert.True(shown["c"].IsCompleted);
    }

    [Fact]
    public void Overlay_leaves_cancelled_tasks_and_unknown_keys_alone_and_survives_a_parent_cycle()
    {
        var tasks = new[] { Task("a", parent: "b"), Task("b", parent: "a"), Task("x", TaskItemStatus.Cancelled) };

        var shown = PendingOverlay.Apply(tasks, [Change("a", PendingKind.Complete), Change("x", PendingKind.Complete), Change("missing", PendingKind.Complete)])
            .ToDictionary(t => t.Key.ItemId);

        Assert.True(shown["a"].IsCompleted);
        Assert.True(shown["b"].IsCompleted);
        Assert.Equal(TaskItemStatus.Cancelled, shown["x"].Status);
    }

    [Fact]
    public void Overlay_uses_the_newest_change_for_a_task_and_returns_the_input_when_there_is_nothing_to_apply()
    {
        var tasks = new[] { Task("a") };

        Assert.Same(tasks, PendingOverlay.Apply(tasks, []));
        var shown = PendingOverlay.Apply(tasks, [Change("a", PendingKind.Reopen, 5), Change("a", PendingKind.Complete, 1)]);
        Assert.True(shown.Single().IsOpen);
    }

    [Fact]
    public async Task Overlay_store_shows_changes_to_readers_but_not_in_the_cache()
    {
        var store = new InMemoryStore();
        await store.ApplyAsync("s", "list", SyncResult.Snapshot<TaskItem>([Task("a")], new SyncState("t")), Ct);
        await store.SaveAsync(Change("a", PendingKind.Complete), Ct);
        var view = new PendingOverlayStore(store, store);

        Assert.True((await view.GetTasksAsync(Ct)).Single().IsCompleted);
        Assert.True((await store.GetTasksAsync(Ct)).Single().IsOpen);
    }

    // ---- TaskChangeService ----

    private sealed class ServiceRig : IDisposable
    {
        public InMemoryStore Store { get; } = new();

        public FakeProvider Provider { get; } = new();

        public TaskChangeService Service { get; }

        public List<TaskChangeEventArgs> Events { get; } = [];

        public ServiceRig()
        {
            Service = new TaskChangeService(Store, Store, Provider, new FixedClock(T0));
            Service.Changed += (_, e) => Events.Add(e);
        }

        public async Task<ISource> AddAsync(ISource source, params CollectionInfo[] collections)
        {
            Provider.Sources[source.Id] = source;
            await Store.SaveCollectionsAsync(new SourceInfo(source.Id, "k", "Source " + source.Id), collections, Ct);
            return source;
        }

        public void Dispose() => Service.Dispose();
    }

    private static CollectionInfo List(string source = "s", bool readOnly = false) => new(source, "list", "List", CollectionKind.TaskList, IsReadOnly: readOnly);

    [Fact]
    public async Task Completing_queues_one_change_and_asks_for_a_push()
    {
        using var rig = new ServiceRig();
        await rig.AddAsync(new WritableSource("s"), List());

        await rig.Service.CompleteAsync(K("a"), Ct);
        await rig.Service.CompleteAsync(K("a"), Ct);

        var change = Assert.Single(await rig.Store.GetAllAsync(Ct));
        Assert.Equal((K("a"), PendingKind.Complete, PendingState.Queued, T0), (change.Key, change.Kind, change.State, change.CreatedAt));
        Assert.True(Assert.Single(rig.Events).NeedsPush);
    }

    [Fact]
    public async Task Tick_then_untick_cancels_out_and_sends_nothing()
    {
        using var rig = new ServiceRig();
        await rig.AddAsync(new WritableSource("s"), List());

        await rig.Service.CompleteAsync(K("a"), Ct);
        await rig.Service.ReopenAsync(K("a"), Ct);

        Assert.Empty(await rig.Store.GetAllAsync(Ct));
        Assert.False(rig.Events[^1].NeedsPush);
    }

    [Fact]
    public async Task Untick_of_a_failed_completion_cancels_it_too()
    {
        using var rig = new ServiceRig();
        await rig.AddAsync(new WritableSource("s"), List());
        await rig.Store.SaveAsync(Change("a", PendingKind.Complete, state: PendingState.Failed), Ct);

        await rig.Service.ReopenAsync(K("a"), Ct);

        Assert.Empty(await rig.Store.GetAllAsync(Ct));
    }

    [Fact]
    public async Task A_source_that_cannot_write_or_a_read_only_list_refuses_changes_and_has_no_checkbox()
    {
        using var rig = new ServiceRig();
        await rig.AddAsync(new ScriptedSource("ro", SyncRig.List("ro", "list")), SyncRig.List("ro", "list"));
        await rig.AddAsync(new WritableSource("w"), List("w", readOnly: true));
        await rig.AddAsync(new WritableSource("ok"), List("ok"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CompleteAsync(K("a", "ro"), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CompleteAsync(K("a", "w"), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CompleteAsync(K("a", "unknown"), Ct));
        var snapshot = await rig.Service.GetSnapshotAsync(Ct);

        Assert.False(snapshot.CanChange(K("a", "ro")));
        Assert.False(snapshot.CanChange(K("a", "w")));
        Assert.True(snapshot.CanChange(K("a", "ok")));
        Assert.Empty(await rig.Store.GetAllAsync(Ct));
    }

    [Fact]
    public async Task A_source_that_can_only_re_date_offers_the_due_date_but_not_completion()
    {
        using var rig = new ServiceRig();
        await rig.AddAsync(new WritableSource("d") { Supported = TaskChangeKinds.DueDate }, List("d"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.CompleteAsync(K("a", "d"), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.ReopenAsync(K("a", "d"), Ct));
        Assert.Empty(await rig.Store.GetAllAsync(Ct));
        await rig.Service.SetDueAsync(K("a", "d"), new DueDate(new DateOnly(2026, 12, 20)), Ct);
        var snapshot = await rig.Service.GetSnapshotAsync(Ct);

        Assert.False(snapshot.CanChange(K("a", "d")));
        Assert.True(snapshot.CanChangeDue(K("a", "d")));
        Assert.Equal(PendingKind.SetDue, Assert.Single(await rig.Store.GetAllAsync(Ct)).Kind);
    }

    [Fact]
    public async Task A_source_that_can_only_complete_refuses_a_due_date()
    {
        using var rig = new ServiceRig();
        await rig.AddAsync(new WritableSource("c") { Supported = TaskChangeKinds.Completion }, List("c"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.SetDueAsync(K("a", "c"), null, Ct));
        await rig.Service.CompleteAsync(K("a", "c"), Ct);
        var snapshot = await rig.Service.GetSnapshotAsync(Ct);

        Assert.True(snapshot.CanChange(K("a", "c")));
    }

    [Fact]
    public void The_pane_can_offer_a_due_date_where_it_cannot_offer_completion()
    {
        var details = new TaskDetails(Task("a"), "List", null, "Source", null, [], false, CanChange: false, CanChangeDue: true);

        var content = TaskDetailsBuilder.Create(details, Warsaw);

        Assert.False(content.CanChange);
        Assert.True(content.CanChangeDue);
    }

    [Fact]
    public async Task Discard_removes_a_change_and_retry_queues_a_failed_one_again()
    {
        using var rig = new ServiceRig();
        await rig.AddAsync(new WritableSource("s"), List());
        var failed = Change("a", PendingKind.Complete, state: PendingState.Failed) with { Attempts = 3, Error = "no" };
        await rig.Store.SaveAsync(failed, Ct);
        await rig.Store.SaveAsync(Change("b", PendingKind.Complete), Ct);

        await rig.Service.RetryAsync(failed.Id, Ct);
        var retried = (await rig.Store.GetAllAsync(Ct)).Single(c => c.Id == failed.Id);
        await rig.Service.DiscardAsync(retried.Id, Ct);

        Assert.Equal((PendingState.Queued, 0, null), (retried.State, retried.Attempts, retried.Error));
        Assert.Equal("b", Assert.Single(await rig.Store.GetAllAsync(Ct)).Key.ItemId);
    }

    // ---- Engine ----

    private sealed class EngineRig : IDisposable
    {
        public InMemoryStore Store { get; } = new();

        public FakeProvider Provider { get; } = new();

        public FixedClock Clock { get; } = new(T0);

        public SyncEngine Engine { get; }

        public WritableSource Source { get; } = new("s", List());

        public EngineRig()
        {
            Engine = new SyncEngine(Store, Store, Provider, Clock, pendingChanges: Store);
            Provider.Sources["s"] = Source;
            Store.SaveSourceAsync(new SourceInfo("s", "k", "Source"), SourceConfig.Empty, Ct).GetAwaiter().GetResult();
        }

        public Task<SourceStatus> StatusAsync() => Engine.GetStatusesAsync(Ct).ContinueWith(t => t.Result.Single(), Ct, TaskContinuationOptions.None, TaskScheduler.Default);

        public void Dispose() => Engine.Dispose();
    }

    [Fact]
    public async Task The_queue_is_sent_in_order_before_the_pull_and_then_removed()
    {
        using var rig = new EngineRig();
        await rig.Store.SaveAsync(Change("b", PendingKind.Reopen, 2), Ct);
        await rig.Store.SaveAsync(Change("a", PendingKind.Complete, 1), Ct);

        await rig.Engine.SyncSourceAsync("s", Ct);

        Assert.Equal(["Complete a", "Reopen b", "sync"], rig.Source.Log);
        Assert.Empty(await rig.Store.GetAllAsync(Ct));
        Assert.Equal(SourceStatusKind.Ok, (await rig.StatusAsync()).Kind);
    }

    [Fact]
    public async Task A_pull_between_the_tick_and_the_push_does_not_undo_the_change()
    {
        using var rig = new EngineRig();
        var view = new PendingOverlayStore(rig.Store, rig.Store);
        var old = Task("a");
        rig.Source.OnSync = _ => SyncResult.Snapshot<TaskItem>([old], new SyncState("t"));
        await rig.Engine.SyncSourceAsync("s", Ct);
        await rig.Store.SaveAsync(Change("a", PendingKind.Complete), Ct);

        // The source is unreachable for the push, so the cache still says open while the user sees it completed.
        rig.Source.OnWrite = (_, _) => throw new SourceUnavailableException("offline");
        await rig.Engine.SyncSourceAsync("s", Ct);

        Assert.True((await rig.Store.GetTasksAsync(Ct)).Single().IsOpen);
        Assert.True((await view.GetTasksAsync(Ct)).Single().IsCompleted);
        var change = Assert.Single(await rig.Store.GetAllAsync(Ct));
        Assert.Equal((PendingState.Queued, 1), (change.State, change.Attempts));
        Assert.Equal(SourceStatusKind.Offline, (await rig.StatusAsync()).Kind);
    }

    [Fact]
    public async Task Rejected_credentials_keep_the_change_queued()
    {
        using var rig = new EngineRig();
        await rig.Store.SaveAsync(Change("a", PendingKind.Complete), Ct);
        rig.Source.OnWrite = (_, _) => throw new SourceAuthException("no");

        await rig.Engine.SyncSourceAsync("s", Ct);

        Assert.Equal(PendingState.Queued, Assert.Single(await rig.Store.GetAllAsync(Ct)).State);
        Assert.Equal(SourceStatusKind.NeedsAttention, (await rig.StatusAsync()).Kind);
    }

    [Fact]
    public async Task A_refused_change_is_marked_failed_and_the_rest_still_go()
    {
        using var rig = new EngineRig();
        await rig.Store.SaveAsync(Change("a", PendingKind.Complete, 1), Ct);
        await rig.Store.SaveAsync(Change("b", PendingKind.Complete, 2), Ct);
        rig.Source.OnWrite = (_, key) => key.ItemId == "a" ? throw new SourceException("Todoist refused the change.") : new WriteResult(WriteOutcome.Applied);

        await rig.Engine.SyncSourceAsync("s", Ct);

        var left = Assert.Single(await rig.Store.GetAllAsync(Ct));
        Assert.Equal(("a", PendingState.Failed, "Todoist refused the change."), (left.Key.ItemId, left.State, left.Error));
        Assert.Contains("sync", rig.Source.Log);
        Assert.Equal(SourceStatusKind.Ok, (await rig.StatusAsync()).Kind);
    }

    [Fact]
    public async Task A_task_deleted_remotely_drops_the_change_and_says_so()
    {
        using var rig = new EngineRig();
        await rig.Store.SaveAsync(Change("a", PendingKind.Complete), Ct);
        rig.Source.OnWrite = (_, _) => new WriteResult(WriteOutcome.NotFound);

        await rig.Engine.SyncSourceAsync("s", Ct);

        Assert.Empty(await rig.Store.GetAllAsync(Ct));
        Assert.Contains("no longer exists", (await rig.StatusAsync()).Warning);
    }

    [Fact]
    public async Task Changes_for_a_source_that_stopped_allowing_them_become_failed()
    {
        using var rig = new EngineRig();
        rig.Provider.Sources["s"] = new ScriptedSource("s", SyncRig.List("s", "list")) { OnTasks = (_, _) => System.Threading.Tasks.Task.FromResult(SyncResult.Snapshot<TaskItem>([], new SyncState("t"), confirmedEmpty: true)) };
        await rig.Store.SaveAsync(Change("a", PendingKind.Complete), Ct);

        await rig.Engine.SyncSourceAsync("s", Ct);

        var change = Assert.Single(await rig.Store.GetAllAsync(Ct));
        Assert.Equal(PendingState.Failed, change.State);
        Assert.Contains("switched off", change.Error);
    }

    // ---- Views ----

    [Fact]
    public async Task The_list_and_details_carry_the_checkbox_and_pending_state()
    {
        using var rig = new ServiceRig();
        await rig.AddAsync(new WritableSource("s"), List());
        await rig.Store.ApplyAsync("s", "list", SyncResult.Snapshot<TaskItem>([Task("a"), Task("b")], new SyncState("t")), Ct);
        await rig.Service.CompleteAsync(K("b"), Ct);
        var view = new PendingOverlayStore(rig.Store, rig.Store);
        var clock = new FixedClock(T0);

        var groups = await new TaskListService(view, rig.Store, clock, rig.Service).GetAsync(
            new TaskListQuery(TaskFilter.Default with { Status = TaskStatusFilter.All }, new TaskSort(TaskSortField.Title), TaskGrouping.None, TimeZoneInfo.Utc), Ct);
        var rows = groups.Single().Rows.ToDictionary(r => r.Task.Key.ItemId);
        var details = await new TaskDetailsService(view, rig.Store, clock, rig.Service).GetAsync(K("b"), TimeZoneInfo.Utc, Ct);

        Assert.True(rows["a"].CanChange);
        Assert.Null(rows["a"].Pending);
        Assert.True(rows["b"].Task.IsCompleted);
        Assert.Equal(PendingKind.Complete, rows["b"].Pending!.Kind);
        Assert.True(details!.CanChange);
        Assert.True(details.Task.IsCompleted);
        Assert.NotNull(details.Pending);
    }

    // ---- Due dates and moves ----

    private static readonly TimeZoneInfo Warsaw = TimeZoneInfo.FindSystemTimeZoneById("Europe/Warsaw");

    private static CollectionInfo Cal(string source = "s", bool readOnly = false) => new(source, "cal", "Cal", CollectionKind.Calendar, IsReadOnly: readOnly);

    private static CalendarEvent Event(string id, EventTime? time = null, Attendee? organizer = null, IReadOnlyList<Attendee>? attendees = null, Recurrence? recurrence = null, ItemKey? key = null) =>
        new(key ?? new ItemKey("s", "cal", id), "Event " + id, time ?? new TimedEvent(T0, T0.AddHours(1)), Organizer: organizer, Attendees: attendees, Recurrence: recurrence);

    [Fact]
    public void Due_values_and_event_times_survive_the_stored_text_form()
    {
        TaskDue?[] dues = [null, new DueDate(new DateOnly(2026, 12, 14)), new DueDateTime(new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.FromHours(1)), "Europe/Warsaw"), new DueDateTime(T0)];
        foreach (var due in dues)
        {
            Assert.True(ChangePayload.TryDecodeDue(ChangePayload.EncodeDue(due), out var back));
            Assert.Equal(due, back);
        }

        EventTime[] times = [new AllDayEvent(new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 16)), new TimedEvent(T0, T0.AddHours(2), "Europe/Warsaw"), new TimedEvent(T0, T0, IsFloating: true)];
        foreach (var time in times)
        {
            Assert.True(ChangePayload.TryDecodeTime(ChangePayload.EncodeTime(time), out var back));
            Assert.Equal(time, back);
        }

        Assert.False(ChangePayload.TryDecodeDue("later", out _));
        Assert.False(ChangePayload.TryDecodeDue(null, out _));
        Assert.False(ChangePayload.TryDecodeTime("span:x|y||0", out _));
        Assert.False(ChangePayload.TryDecodeTime($"span:{T0:O}|{T0.AddHours(-1):O}||0", out _));
    }

    [Fact]
    public void Overlay_shows_a_new_due_date_and_clears_it_and_the_newest_wins()
    {
        var tasks = new[] { Task("a") with { Due = new DueDate(new DateOnly(2026, 12, 1)) }, Task("b") with { Due = new DueDate(new DateOnly(2026, 12, 1)) }, Task("c") };
        PendingChange Due(string id, TaskDue? due, int seconds) => Change(id, PendingKind.SetDue, seconds) with { Payload = ChangePayload.EncodeDue(due) };

        var shown = PendingOverlay.Apply(tasks, [Due("a", new DueDate(new DateOnly(2026, 12, 5)), 1), Due("a", new DueDate(new DateOnly(2026, 12, 9)), 2), Due("b", null, 1), Change("c", PendingKind.SetDue) with { Payload = "garbage" }])
            .ToDictionary(t => t.Key.ItemId);

        Assert.Equal(new DueDate(new DateOnly(2026, 12, 9)), shown["a"].Due);
        Assert.Null(shown["b"].Due);
        Assert.Null(shown["c"].Due);
    }

    [Fact]
    public void A_due_change_does_not_hide_a_completion_change_on_the_same_task()
    {
        var tasks = new[] { Task("a") };

        var shown = PendingOverlay.Apply(tasks, [Change("a", PendingKind.Complete, 1), Change("a", PendingKind.SetDue, 2) with { Payload = ChangePayload.EncodeDue(null) }]).Single();

        Assert.True(shown.IsCompleted);
    }

    [Fact]
    public void Overlay_moves_events_and_leaves_others()
    {
        var moved = new TimedEvent(T0.AddDays(1), T0.AddDays(1).AddHours(1));
        var events = new[] { Event("a"), Event("b") };
        var change = new PendingChange(Guid.NewGuid(), new ItemKey("s", "cal", "a"), PendingKind.Reschedule, T0, Payload: ChangePayload.EncodeTime(moved));

        var shown = PendingOverlay.Apply(events, [change]);

        Assert.Equal(moved, shown[0].Time);
        Assert.Equal(events[1], shown[1]);
        Assert.Same(events, PendingOverlay.Apply(events, []));
    }

    [Fact]
    public void Overlay_shows_a_moved_occurrence_as_the_exception_it_will_become_and_edits_an_existing_one()
    {
        var series = Event("s1", recurrence: new Recurrence("FREQ=DAILY"));
        var exception = Event("s1", key: new ItemKey("s", "cal", "s1", T0.AddDays(2)), time: new TimedEvent(T0.AddDays(2), T0.AddDays(2).AddHours(1)));
        var first = new TimedEvent(T0.AddDays(1).AddHours(3), T0.AddDays(1).AddHours(4));
        var second = new TimedEvent(T0.AddDays(2).AddHours(5), T0.AddDays(2).AddHours(6));
        PendingChange Move(DateTimeOffset original, EventTime to) =>
            new(Guid.NewGuid(), series.Key with { RecurrenceId = original }, PendingKind.Reschedule, T0, Payload: ChangePayload.EncodeTime(to));

        var shown = PendingOverlay.Apply([series, exception], [Move(T0.AddDays(1), first), Move(T0.AddDays(2), second)]);

        Assert.Equal(3, shown.Count);
        Assert.Equal(series, shown[0]);
        Assert.Equal(second, shown.Single(e => e.Key.RecurrenceId == T0.AddDays(2)).Time);
        var created = shown.Single(e => e.Key.RecurrenceId == T0.AddDays(1));
        Assert.Equal((first, null, "Event s1"), (created.Time, created.Recurrence, created.Title));

        // No series in the list (not loaded): nothing to base an exception on.
        Assert.Empty(PendingOverlay.Apply(Array.Empty<CalendarEvent>(), [Move(T0.AddDays(1), first)]));
    }

    [Fact]
    public void A_generated_occurrence_is_moved_under_the_series_key_with_its_original_start()
    {
        var series = Event("s1", recurrence: new Recurrence("FREQ=DAILY"));
        var timed = new EventOccurrence(series, new TimedEvent(T0.AddDays(3), T0.AddDays(3).AddHours(1)));
        var allDaySeries = Event("d1", new AllDayEvent(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 2)), recurrence: new Recurrence("FREQ=WEEKLY"));
        var allDay = new EventOccurrence(allDaySeries, new AllDayEvent(new DateOnly(2026, 12, 8), new DateOnly(2026, 12, 9)));
        var single = Event("one");
        var alreadyException = Event("s1", key: new ItemKey("s", "cal", "s1", T0.AddDays(1)));

        Assert.Equal(series.Key with { RecurrenceId = T0.AddDays(3) }, EventReschedule.KeyOf(timed, Warsaw));
        Assert.Equal(allDaySeries.Key with { RecurrenceId = new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero) }, EventReschedule.KeyOf(allDay, Warsaw));
        Assert.Equal(single.Key, EventReschedule.KeyOf(new EventOccurrence(single, single.Time), Warsaw));
        Assert.Equal(alreadyException.Key, EventReschedule.KeyOf(new EventOccurrence(alreadyException, alreadyException.Time, IsOverride: true), Warsaw));
    }

    [Fact]
    public async Task Overlay_store_moves_events_for_readers_but_not_in_the_cache()
    {
        var store = new InMemoryStore();
        var ev = Event("a");
        await store.ApplyAsync("s", "cal", SyncResult.Snapshot<CalendarEvent>([ev], new SyncState("t")), Ct);
        var moved = new TimedEvent(T0.AddHours(5), T0.AddHours(6));
        await store.SaveAsync(new PendingChange(Guid.NewGuid(), ev.Key, PendingKind.Reschedule, T0, Payload: ChangePayload.EncodeTime(moved)), Ct);
        var view = new PendingOverlayStore(store, store);

        var seen = Assert.Single(await view.GetEventCandidatesAsync(T0.AddDays(-1), T0.AddDays(1), TimeZoneInfo.Utc, Ct));
        var cached = Assert.Single(await store.GetEventCandidatesAsync(T0.AddDays(-1), T0.AddDays(1), TimeZoneInfo.Utc, Ct));

        Assert.Equal(moved, seen.Time);
        Assert.Equal(ev.Time, cached.Time);
    }

    [Fact]
    public async Task Setting_the_due_date_again_replaces_the_queued_value_and_keeps_one_change()
    {
        using var rig = new ServiceRig();
        await rig.AddAsync(new WritableSource("s"), List());

        await rig.Service.SetDueAsync(K("a"), new DueDate(new DateOnly(2026, 12, 5)), Ct);
        await rig.Service.CompleteAsync(K("a"), Ct);
        await rig.Service.SetDueAsync(K("a"), null, Ct);

        var all = await rig.Store.GetAllAsync(Ct);
        Assert.Equal([PendingKind.Complete, PendingKind.SetDue], all.Select(c => c.Kind).Order());
        Assert.Equal("none", all.Single(c => c.Kind == PendingKind.SetDue).Payload);
        Assert.True(rig.Events[^1].NeedsPush);
    }

    [Fact]
    public async Task A_move_keeps_the_version_the_user_first_saw_and_a_retry_drops_it()
    {
        using var rig = new ServiceRig();
        await rig.AddAsync(new MovableCalendar("s", Cal()), Cal());
        var first = new TimedEvent(T0.AddHours(1), T0.AddHours(2));
        var second = new TimedEvent(T0.AddHours(3), T0.AddHours(4));

        await rig.Service.RescheduleAsync(new ItemKey("s", "cal", "a"), first, "v1", Ct);
        await rig.Service.RescheduleAsync(new ItemKey("s", "cal", "a"), second, "v2-not-seen-by-source", Ct);
        var queued = Assert.Single(await rig.Store.GetAllAsync(Ct));
        await rig.Store.SaveAsync(queued with { State = PendingState.Failed, Error = "changed" }, Ct);
        await rig.Service.RetryAsync(queued.Id, Ct);
        var retried = Assert.Single(await rig.Store.GetAllAsync(Ct));

        Assert.Equal("v1", queued.BaseVersion);
        Assert.Equal(ChangePayload.EncodeTime(second), queued.Payload);
        Assert.Null(retried.BaseVersion);
        Assert.Equal(PendingState.Queued, retried.State);
    }

    [Fact]
    public async Task Moving_needs_a_writable_calendar_and_changing_a_date_needs_a_writable_task_list()
    {
        using var rig = new ServiceRig();
        await rig.AddAsync(new MovableCalendar("m", Cal("m")), Cal("m"));
        await rig.AddAsync(new MovableCalendar("ro", Cal("ro", readOnly: true)), Cal("ro", readOnly: true));
        await rig.AddAsync(new WritableSource("w"), List("w"));
        var time = new TimedEvent(T0, T0.AddHours(1));

        await rig.Service.RescheduleAsync(new ItemKey("m", "cal", "a"), time, null, Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.RescheduleAsync(new ItemKey("ro", "cal", "a"), time, null, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.RescheduleAsync(K("a", "w"), time, null, Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Service.SetDueAsync(new ItemKey("m", "cal", "a"), null, Ct));
        var snapshot = await rig.Service.GetSnapshotAsync(Ct);

        Assert.True(snapshot.CanChange(new ItemKey("m", "cal", "a")));
        Assert.False(snapshot.CanChange(new ItemKey("ro", "cal", "a")));
        Assert.True(snapshot.CanChange(K("a", "w")));
        Assert.Single(await rig.Store.GetAllAsync(Ct));
    }

    [Fact]
    public async Task The_engine_sends_due_changes_and_moves_with_their_values_and_version()
    {
        using var rig = new EngineRig();
        var calendar = new MovableCalendar("s", Cal());
        rig.Provider.Sources["s"] = new BothSource(rig.Source, calendar);
        var time = new TimedEvent(T0.AddHours(1), T0.AddHours(2));
        await rig.Store.SaveAsync(Change("t", PendingKind.SetDue, 1) with { Payload = ChangePayload.EncodeDue(new DueDate(new DateOnly(2026, 12, 14))) }, Ct);
        await rig.Store.SaveAsync(new PendingChange(Guid.NewGuid(), new ItemKey("s", "cal", "e"), PendingKind.Reschedule, T0.AddSeconds(2), Payload: ChangePayload.EncodeTime(time), BaseVersion: "v1"), Ct);

        await rig.Engine.SyncSourceAsync("s", Ct);

        Assert.Equal("SetDue t date:2026-12-14", rig.Source.Log[0]);
        Assert.Equal($"Move e {ChangePayload.EncodeTime(time)} base=v1", Assert.Single(calendar.Log, l => l.StartsWith("Move", StringComparison.Ordinal)));
        Assert.Empty(await rig.Store.GetAllAsync(Ct));
    }

    [Fact]
    public async Task A_conflict_marks_the_move_failed_with_the_message_and_a_garbled_payload_is_failed_too()
    {
        using var rig = new EngineRig();
        var calendar = new MovableCalendar("s", Cal()) { OnMove = _ => throw new SourceConflictException("Changed in the source.") };
        rig.Provider.Sources["s"] = new BothSource(rig.Source, calendar);
        var time = new TimedEvent(T0.AddHours(1), T0.AddHours(2));
        await rig.Store.SaveAsync(new PendingChange(Guid.NewGuid(), new ItemKey("s", "cal", "e"), PendingKind.Reschedule, T0, Payload: ChangePayload.EncodeTime(time), BaseVersion: "v1"), Ct);
        await rig.Store.SaveAsync(Change("t", PendingKind.SetDue, 1) with { Payload = "garbage" }, Ct);

        await rig.Engine.SyncSourceAsync("s", Ct);

        var all = await rig.Store.GetAllAsync(Ct);
        Assert.All(all, c => Assert.Equal(PendingState.Failed, c.State));
        Assert.Contains(all, c => c.Error == "Changed in the source.");
        Assert.Equal(SourceStatusKind.Ok, (await rig.StatusAsync()).Kind);
    }

    [Fact]
    public async Task A_move_for_a_source_that_stopped_allowing_changes_becomes_failed()
    {
        using var rig = new EngineRig();
        await rig.Store.SaveAsync(new PendingChange(Guid.NewGuid(), new ItemKey("s", "cal", "e"), PendingKind.Reschedule, T0, Payload: ChangePayload.EncodeTime(new TimedEvent(T0, T0.AddHours(1)))), Ct);

        await rig.Engine.SyncSourceAsync("s", Ct);

        Assert.Equal("Changes are switched off for this source.", Assert.Single(await rig.Store.GetAllAsync(Ct)).Error);
    }

    /// <summary>One source that is both a writable task source and a writable calendar source.</summary>
    private sealed class BothSource(WritableSource tasks, MovableCalendar calendar) : ISource, IWritableTaskSource, IWritableCalendarSource
    {
        public string Id => tasks.Id;

        public string Kind => tasks.Kind;

        public string DisplayName => tasks.DisplayName;

        public async Task<IReadOnlyList<CollectionInfo>> GetCollectionsAsync(CancellationToken cancellationToken = default) =>
            [.. await tasks.GetCollectionsAsync(cancellationToken), .. await calendar.GetCollectionsAsync(cancellationToken)];

        public Task<SyncResult<TaskItem>> SyncTasksAsync(CollectionInfo collection, SyncState? previous, CancellationToken cancellationToken = default) =>
            tasks.SyncTasksAsync(collection, previous, cancellationToken);

        public Task<SyncResult<CalendarEvent>> SyncEventsAsync(CollectionInfo collection, SyncState? previous, CancellationToken cancellationToken = default) =>
            calendar.SyncEventsAsync(collection, previous, cancellationToken);

        public Task<WriteResult> CompleteAsync(ItemKey key, Guid changeId, CancellationToken cancellationToken = default) => tasks.CompleteAsync(key, changeId, cancellationToken);

        public Task<WriteResult> ReopenAsync(ItemKey key, Guid changeId, CancellationToken cancellationToken = default) => tasks.ReopenAsync(key, changeId, cancellationToken);

        public Task<WriteResult> SetDueAsync(ItemKey key, TaskDue? due, Guid changeId, CancellationToken cancellationToken = default) => tasks.SetDueAsync(key, due, changeId, cancellationToken);

        public Task<WriteResult> RescheduleAsync(ItemKey key, EventTime newTime, string? baseVersion, Guid changeId, CancellationToken cancellationToken = default) =>
            calendar.RescheduleAsync(key, newTime, baseVersion, changeId, cancellationToken);
    }

    // ---- EventReschedule ----

    [Fact]
    public void Only_confirmed_events_can_be_moved_and_attendees_need_the_organiser()
    {
        var self = new Attendee("Me", "me@example.org", IsSelf: true);
        var other = new Attendee("Ann", "ann@example.org");

        Assert.Null(EventReschedule.WhyNot(Event("a")));
        Assert.Null(EventReschedule.WhyNot(Event("a", attendees: [self])));
        Assert.Null(EventReschedule.WhyNot(Event("a", organizer: self, attendees: [self, other])));
        Assert.NotNull(EventReschedule.WhyNot(Event("a", organizer: other, attendees: [self, other])));
        Assert.NotNull(EventReschedule.WhyNot(Event("a", attendees: [self, other])));
        Assert.Null(EventReschedule.WhyNot(Event("a") with { Recurrence = new Recurrence("FREQ=DAILY") }));
        Assert.Null(EventReschedule.WhyNot(Event("a", key: new ItemKey("s", "cal", "a", T0))));
        Assert.NotNull(EventReschedule.WhyNot(Event("a") with { Status = EventStatus.Cancelled }));
        Assert.NotNull(EventReschedule.WhyNot(Event("a") with { AttendeeCount = 30 }));
    }

    [Fact]
    public void Moving_keeps_the_length_and_all_day_events_keep_their_days()
    {
        var timed = new TimedEvent(new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.FromHours(1)), new DateTimeOffset(2026, 12, 10, 10, 30, 0, TimeSpan.FromHours(1)), "Europe/Warsaw");
        var allDay = new AllDayEvent(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 13));

        var movedTimed = Assert.IsType<TimedEvent>(EventReschedule.Move(timed, new DateOnly(2026, 12, 12), new TimeOnly(14, 0), Warsaw));
        var sameTime = Assert.IsType<TimedEvent>(EventReschedule.Move(timed, new DateOnly(2026, 12, 12), null, Warsaw));
        var movedDays = Assert.IsType<AllDayEvent>(EventReschedule.Move(allDay, new DateOnly(2026, 12, 20), new TimeOnly(14, 0), Warsaw));

        Assert.Equal(new DateTimeOffset(2026, 12, 12, 14, 0, 0, TimeSpan.FromHours(1)), movedTimed.Start);
        Assert.Equal(TimeSpan.FromMinutes(90), movedTimed.End - movedTimed.Start);
        Assert.Equal("Europe/Warsaw", movedTimed.TimeZoneId);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.FromHours(1)), sameTime.Start);
        Assert.Equal((new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 23)), (movedDays.Start, movedDays.EndExclusive));
    }

    [Fact]
    public void Moving_across_a_clock_change_uses_the_offset_of_the_new_day()
    {
        var winter = new TimedEvent(new DateTimeOffset(2027, 3, 20, 9, 0, 0, TimeSpan.FromHours(1)), new DateTimeOffset(2027, 3, 20, 10, 0, 0, TimeSpan.FromHours(1)));

        var moved = Assert.IsType<TimedEvent>(EventReschedule.Move(winter, new DateOnly(2027, 3, 29), new TimeOnly(9, 0), Warsaw));

        Assert.Equal(TimeSpan.FromHours(2), moved.Start.Offset);
        Assert.Equal(new DateTimeOffset(2027, 3, 29, 7, 0, 0, TimeSpan.Zero), moved.Start.ToUniversalTime());
    }

    [Fact]
    public void A_due_date_stays_a_date_and_a_due_time_keeps_its_time_of_day()
    {
        var timed = new DueDateTime(new DateTimeOffset(2026, 12, 10, 16, 45, 0, TimeSpan.FromHours(1)), "Europe/Warsaw");

        Assert.Equal(new DueDate(new DateOnly(2026, 12, 14)), EventReschedule.MoveDue(new DueDate(new DateOnly(2026, 12, 10)), new DateOnly(2026, 12, 14), Warsaw));
        Assert.Equal(new DueDate(new DateOnly(2026, 12, 14)), EventReschedule.MoveDue(null, new DateOnly(2026, 12, 14), Warsaw));
        Assert.Equal(new DueDateTime(new DateTimeOffset(2026, 12, 14, 16, 45, 0, TimeSpan.FromHours(1)), "Europe/Warsaw"), EventReschedule.MoveDue(timed, new DateOnly(2026, 12, 14), Warsaw));
    }

    [Fact]
    public void The_version_of_an_event_is_its_last_change_in_utc()
    {
        var stamp = new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.FromHours(1));

        Assert.Null(ChangePayload.VersionOf(Event("a")));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero), DateTimeOffset.Parse(ChangePayload.VersionOf(Event("a") with { LastModified = stamp })!, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void The_pane_offers_a_due_date_only_for_open_tasks_that_do_not_repeat_and_can_be_changed()
    {
        var due = new DueDateTime(new DateTimeOffset(2026, 12, 10, 23, 30, 0, TimeSpan.Zero));
        TaskDetails Details(TaskItem task, bool canChange = true) => new(task, "List", null, "Source", null, [], false, canChange);

        var open = TaskDetailsBuilder.Create(Details(Task("a") with { Due = due }), Warsaw);
        var repeating = TaskDetailsBuilder.Create(Details(Task("a") with { Recurrence = new Recurrence("FREQ=DAILY") }), Warsaw);
        var done = TaskDetailsBuilder.Create(Details(Task("a", TaskItemStatus.Completed)), Warsaw);
        var readOnly = TaskDetailsBuilder.Create(Details(Task("a"), canChange: false), Warsaw);

        Assert.True(open.CanChangeDue);
        Assert.Equal(new DateOnly(2026, 12, 11), open.DueDay);
        Assert.False(repeating.CanChangeDue);
        Assert.False(done.CanChangeDue);
        Assert.False(readOnly.CanChangeDue);
        Assert.Null(readOnly.DueDay);
    }
}

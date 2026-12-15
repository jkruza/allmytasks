using System.Net;
using System.Text.Json;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using AllMyTasks.Core.Storage;
using AllMyTasks.Core.Sync;
using AllMyTasks.Core.Tasks;

namespace AllMyTasks.Providers.Google.Tests;

public class TaskWriteTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly ItemKey Task1 = new(Setup.SourceId, "list1", "t1");

    private static (FakeHandler Handler, ISource Source) Create(Func<HttpRequestMessage, string, HttpResponseMessage> api, bool tasks = true, bool calendar = false)
    {
        var handler = new FakeHandler();
        handler.Respond = (request, body) => request.RequestUri!.Host is "oauth2.googleapis.com" ? FakeHandler.Json(Setup.Token()) : api(request, body);
        var secrets = new InMemorySecretStore();
        secrets.SetAsync(Setup.SourceId, GoogleAuth.RefreshTokenField, Setup.RefreshToken, Ct).GetAwaiter().GetResult();
        secrets.SetAsync(Setup.SourceId, GoogleAuth.ScopesField, GoogleAuth.CalendarScope + " " + GoogleAuth.TasksWriteScope, Ct).GetAwaiter().GetResult();

        var factory = new GoogleFactory(handler, defaultClientId: Setup.ClientId, defaultClientSecret: Setup.ClientSecret);
        var values = new Dictionary<string, string> { [GoogleFactory.TasksField] = "true" };
        if (calendar)
        {
            values[GoogleFactory.CalendarField] = "true";
        }

        if (tasks)
        {
            values[GoogleFactory.AllowTaskChangesField] = "true";
        }

        return (handler, factory.Create(Setup.SourceId, "Google", new SourceConfig(values), secrets, (_, _) => throw new InvalidOperationException("No browser expected."), new ManualTime(Setup.Now)));
    }

    private static HttpResponseMessage Task() => FakeHandler.Json("{\"id\":\"t1\",\"status\":\"completed\"}");

    private static IWritableTaskSource Writable(ISource source) => Assert.IsAssignableFrom<IWritableTaskSource>(source);

    private static JsonElement Body(FakeHandler handler) => JsonDocument.Parse(handler.Requests.Last().Body).RootElement;

    [Fact]
    public void Task_writing_is_only_offered_when_its_own_switch_is_on()
    {
        var (_, off) = Create((_, _) => Task(), tasks: false);
        var (_, on) = Create((_, _) => Task());

        Assert.IsNotType<IWritableTaskSource>(off, exactMatch: false);
        Assert.IsAssignableFrom<IWritableTaskSource>(on);
    }

    [Fact]
    public void The_switch_is_a_bool_field_that_is_off_when_missing_and_says_it_is_a_preview()
    {
        using var factory = new GoogleFactory(new FakeHandler(), defaultClientId: Setup.ClientId);

        var field = factory.ConfigSchema.Fields.Single(f => f.Key == GoogleFactory.AllowTaskChangesField);

        Assert.Equal(FieldKind.Bool, field.Kind);
        Assert.False(field.Required);
        Assert.Contains("(preview)", field.Label, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Task_lists_are_writable_only_with_the_switch_on_and_calendars_keep_their_own_switch()
    {
        var (_, on) = Create((request, _) => request.RequestUri!.Host == "tasks.googleapis.com" ? Setup.Page("{\"id\":\"list1\",\"title\":\"Mine\"}") : Setup.Page("{\"id\":\"cal\",\"summary\":\"Cal\",\"accessRole\":\"owner\",\"selected\":true}"), calendar: true);
        var (_, off) = Create((_, _) => Setup.Page("{\"id\":\"list1\",\"title\":\"Mine\"}"), tasks: false);

        var allowed = await on.GetCollectionsAsync(Ct);
        var refused = await off.GetCollectionsAsync(Ct);

        Assert.False(allowed.Single(c => c.Kind == CollectionKind.TaskList).IsReadOnly);
        Assert.True(allowed.Single(c => c.Kind == CollectionKind.Calendar).IsReadOnly);
        Assert.All(refused, c => Assert.True(c.IsReadOnly));
    }

    [Fact]
    public async Task Completing_patches_only_the_status_of_that_task()
    {
        var (handler, source) = Create((_, _) => Task());

        var result = await Writable(source).CompleteAsync(Task1, Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.Applied, result.Outcome);
        var call = Assert.Single(handler.ApiRequests);
        Assert.Equal(HttpMethod.Patch, call.Method);
        Assert.Equal("/tasks/v1/lists/list1/tasks/t1", call.RequestUri!.AbsolutePath);
        Assert.Equal("Bearer " + Setup.AccessToken, call.Headers.Authorization!.ToString());
        var body = Body(handler);
        Assert.Equal(["status"], body.EnumerateObject().Select(p => p.Name));
        Assert.Equal("completed", body.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Reopening_sets_needsAction_and_clears_the_completion_time()
    {
        var (handler, source) = Create((_, _) => Task());

        await Writable(source).ReopenAsync(Task1, Guid.NewGuid(), Ct);

        var body = Body(handler);
        Assert.Equal("needsAction", body.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("completed").ValueKind);
    }

    [Fact]
    public async Task A_due_date_is_sent_as_midnight_utc_and_clearing_sends_an_explicit_null()
    {
        var (handler, source) = Create((_, _) => Task());

        await Writable(source).SetDueAsync(Task1, new DueDate(new DateOnly(2026, 12, 20)), Guid.NewGuid(), Ct);
        var set = Body(handler);
        await Writable(source).SetDueAsync(Task1, null, Guid.NewGuid(), Ct);
        var cleared = Body(handler);

        Assert.Equal("2026-12-20T00:00:00.000Z", set.GetProperty("due").GetString());
        Assert.Equal(["due"], set.EnumerateObject().Select(p => p.Name));
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("due").ValueKind);
    }

    [Fact]
    public void A_due_with_a_time_keeps_its_own_day_because_google_stores_no_time()
    {
        var late = new DueDateTime(new DateTimeOffset(2026, 12, 20, 23, 30, 0, TimeSpan.FromHours(1)));

        Assert.Equal("2026-12-20T00:00:00.000Z", WritableGoogleSource.DueText(late));
    }

    [Fact]
    public async Task A_task_that_is_gone_is_not_found_and_another_sources_task_is_refused()
    {
        var (_, gone) = Create((_, _) => FakeHandler.Json("{\"error\":{\"code\":404}}", HttpStatusCode.NotFound));
        var (_, other) = Create((_, _) => Task());

        Assert.Equal(WriteOutcome.NotFound, (await Writable(gone).CompleteAsync(Task1, Guid.NewGuid(), Ct)).Outcome);
        await Assert.ThrowsAsync<SourceException>(() => Writable(other).CompleteAsync(Task1 with { SourceId = "elsewhere" }, Guid.NewGuid(), Ct));
    }

    [Fact]
    public void The_broader_tasks_scope_also_covers_reading_and_a_read_only_sign_in_does_not_cover_writing()
    {
        Assert.True(GoogleAuth.Covers(GoogleAuth.TasksWriteScope, [GoogleAuth.TasksScope]));
        Assert.False(GoogleAuth.Covers(GoogleAuth.TasksScope, [GoogleAuth.TasksWriteScope]));
        Assert.False(GoogleAuth.Covers(null, [GoogleAuth.TasksWriteScope]));
    }

    [Fact]
    public async Task Switching_task_changes_on_asks_for_a_new_sign_in_instead_of_using_the_read_only_token()
    {
        var secrets = new InMemorySecretStore();
        var handler = new FakeHandler();
        handler.Respond = (_, _) => FakeHandler.Json(Setup.Token());
        await secrets.SetAsync(Setup.SourceId, GoogleAuth.RefreshTokenField, Setup.RefreshToken, Ct);
        await secrets.SetAsync(Setup.SourceId, GoogleAuth.ScopesField, GoogleAuth.TasksScope, Ct);
        var factory = new GoogleFactory(handler, defaultClientId: Setup.ClientId, defaultClientSecret: Setup.ClientSecret);
        var config = new SourceConfig(new Dictionary<string, string> { [GoogleFactory.TasksField] = "true", [GoogleFactory.AllowTaskChangesField] = "true" });
        using var fresh = (IDisposable)factory.Create(Setup.SourceId, "Google", config, secrets, (_, _) => throw new InvalidOperationException("browser opened"), new ManualTime(Setup.Now));

        await Assert.ThrowsAnyAsync<Exception>(() => ((ISource)fresh).GetCollectionsAsync(Ct));

        Assert.Null(await secrets.GetAsync(Setup.SourceId, GoogleAuth.RefreshTokenField, Ct));
    }
}

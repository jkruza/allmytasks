using System.Net;
using System.Text;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using AllMyTasks.Core.Storage;
using AllMyTasks.Core.Sync;
using AllMyTasks.Core.Tasks;

namespace AllMyTasks.Providers.Jira.Tests;

public class JiraWriteTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly ItemKey Key = new("jira-1", "10000", "10042");

    private static (FakeHandler Handler, ISource Source) Create(Func<HttpRequestMessage, HttpResponseMessage> respond, bool allowChanges = true)
    {
        var handler = new FakeHandler();
        handler.Respond = request =>
        {
            // The request is disposed after sending, so the body is read while it is answered.
            if (request.Content is { } content)
            {
                Bodies[request] = content.ReadAsStringAsync(Ct).GetAwaiter().GetResult();
            }

            return respond(request);
        };
        var secrets = new InMemorySecretStore();
        secrets.SetAsync("jira-1", JiraFactory.TokenField, JiraTests.Secret, Ct).GetAwaiter().GetResult();
        var values = new Dictionary<string, string>
        {
            [JiraFactory.SiteField] = "https://example.atlassian.net",
            [JiraFactory.EmailField] = JiraTests.Email,
        };
        if (allowChanges)
        {
            values[JiraFactory.AllowChangesField] = "true";
        }

        return (handler, new JiraFactory(handler).Create("jira-1", "Work Jira", new SourceConfig(values), secrets));
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<HttpRequestMessage, string> Bodies = new();

    private static string Body(HttpRequestMessage request) => Bodies[request];

    private static HttpResponseMessage Issues(HttpRequestMessage request) =>
        request.Method == HttpMethod.Get
            ? FakeHandler.Json("""{"issues":[{"id":"10042","key":"P-1","fields":{"summary":"x","project":{"id":"10000","key":"P","name":"Project"}}}],"isLast":true}""")
            : new HttpResponseMessage(HttpStatusCode.NoContent);

    [Fact]
    public async Task Without_the_switch_the_source_is_read_only()
    {
        var (_, source) = Create(Issues, allowChanges: false);

        Assert.IsNotAssignableFrom<IWritableTaskSource>(source);
        Assert.All(await source.GetCollectionsAsync(Ct), c => Assert.True(c.IsReadOnly));
    }

    [Fact]
    public async Task With_the_switch_the_lists_are_writable_and_only_due_dates_are_supported()
    {
        var (_, source) = Create(Issues);

        var writable = Assert.IsAssignableFrom<IWritableTaskSource>(source);
        Assert.Equal(TaskChangeKinds.DueDate, writable.SupportedChanges);
        Assert.All(await source.GetCollectionsAsync(Ct), c => Assert.False(c.IsReadOnly));
    }

    [Fact]
    public async Task Setting_a_due_date_puts_the_day_to_the_issue()
    {
        var (handler, source) = Create(Issues);

        var result = await ((IWritableTaskSource)source).SetDueAsync(Key, new DueDate(new DateOnly(2026, 12, 20)), Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.Applied, result.Outcome);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Put, request.Method);
        Assert.Equal("https://example.atlassian.net/rest/api/3/issue/10042", request.RequestUri!.ToString());
        Assert.Equal("""{"fields":{"duedate":"2026-12-20"}}""", Body(request));
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes($"{JiraTests.Email}:{JiraTests.Secret}")), request.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task Clearing_sends_an_explicit_null()
    {
        var (handler, source) = Create(Issues);

        await ((IWritableTaskSource)source).SetDueAsync(Key, null, Guid.NewGuid(), Ct);

        Assert.Equal("""{"fields":{"duedate":null}}""", Body(Assert.Single(handler.Requests)));
    }

    [Fact]
    public async Task A_due_with_a_time_is_sent_as_its_own_day()
    {
        var (handler, source) = Create(Issues);

        await ((IWritableTaskSource)source).SetDueAsync(Key, new DueDateTime(new DateTimeOffset(2026, 12, 20, 23, 30, 0, TimeSpan.FromHours(1))), Guid.NewGuid(), Ct);

        Assert.Equal("""{"fields":{"duedate":"2026-12-20"}}""", Body(Assert.Single(handler.Requests)));
    }

    [Fact]
    public async Task A_missing_issue_is_reported_as_not_found()
    {
        var (_, source) = Create(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var result = await ((IWritableTaskSource)source).SetDueAsync(Key, null, Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.NotFound, result.Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task A_refused_edit_fails_that_change_without_blaming_the_token_or_leaking_the_reply(HttpStatusCode status)
    {
        var (_, source) = Create(_ => FakeHandler.Json("""{"errorMessages":["SECRET issue text"]}""", status));

        var ex = await Assert.ThrowsAsync<SourceException>(() => ((IWritableTaskSource)source).SetDueAsync(Key, null, Guid.NewGuid(), Ct));

        Assert.IsNotType<SourceAuthException>(ex);
        Assert.DoesNotContain("SECRET", ex.Message + ex.Diagnostics, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rejected_token_is_an_auth_failure_and_a_slow_down_is_retried_later()
    {
        var (_, rejected) = Create(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        await Assert.ThrowsAsync<SourceAuthException>(() => ((IWritableTaskSource)rejected).SetDueAsync(Key, null, Guid.NewGuid(), Ct));

        var (_, limited) = Create(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        await Assert.ThrowsAsync<SourceUnavailableException>(() => ((IWritableTaskSource)limited).SetDueAsync(Key, null, Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task An_issue_id_that_is_not_a_number_is_never_put_in_the_address()
    {
        var (handler, source) = Create(Issues);

        await Assert.ThrowsAsync<SourceDataException>(() => ((IWritableTaskSource)source).SetDueAsync(new ItemKey("jira-1", "10000", "../../x"), null, Guid.NewGuid(), Ct));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_task_of_another_source_is_refused()
    {
        var (handler, source) = Create(Issues);

        await Assert.ThrowsAsync<SourceException>(() => ((IWritableTaskSource)source).SetDueAsync(new ItemKey("other", "10000", "1"), null, Guid.NewGuid(), Ct));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_write_makes_the_next_pull_ask_jira_again()
    {
        var (handler, source) = Create(Issues);
        var collection = (await source.GetCollectionsAsync(Ct)).Single();
        await ((ITaskSource)source).SyncTasksAsync(collection, null, Ct);
        var searches = handler.Requests.Count(r => r.Method == HttpMethod.Get);

        await ((IWritableTaskSource)source).SetDueAsync(Key, null, Guid.NewGuid(), Ct);
        await ((ITaskSource)source).SyncTasksAsync(collection, null, Ct);

        Assert.Equal(searches + 1, handler.Requests.Count(r => r.Method == HttpMethod.Get));
    }

    [Fact]
    public void The_setup_offers_the_switch_off_by_default_and_says_it_never_completes()
    {
        using var factory = new JiraFactory();

        var field = Assert.Single(factory.ConfigSchema.Fields, f => f.Key == JiraFactory.AllowChangesField);
        Assert.Equal(FieldKind.Bool, field.Kind);
        Assert.Contains("(preview)", field.Label, StringComparison.Ordinal);
        Assert.Contains("never completes", field.Help, StringComparison.Ordinal);
    }
}

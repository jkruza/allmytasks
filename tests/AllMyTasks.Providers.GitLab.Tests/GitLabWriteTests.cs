using System.Net;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using AllMyTasks.Core.Storage;
using AllMyTasks.Core.Sync;
using AllMyTasks.Core.Tasks;

namespace AllMyTasks.Providers.GitLab.Tests;

public class GitLabWriteTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;

    // Global id 501 is issue #12 of project 7.
    private static readonly ItemKey Key = new("gl-1", "7", "issue-501");

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<HttpRequestMessage, string> Bodies = new();

    private static string Body(HttpRequestMessage request) => Bodies[request];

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
        secrets.SetAsync("gl-1", GitLabFactory.TokenField, GitLabTests.Secret, Ct).GetAwaiter().GetResult();
        var values = new Dictionary<string, string> { [GitLabFactory.BaseUrlField] = "https://gitlab.example.com" };
        if (allowChanges)
        {
            values[GitLabFactory.AllowChangesField] = "true";
        }

        return (handler, new GitLabFactory(handler).Create("gl-1", "GitLab", new SourceConfig(values), secrets));
    }

    private const string _projectIssues = """[{"id":500,"iid":11,"project_id":7,"title":"Other"},{"id":501,"iid":12,"project_id":7,"title":"Mine"}]""";

    private static HttpResponseMessage Server(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Put)
        {
            return FakeHandler.Json("{}");
        }

        if (path.EndsWith("/api/v4/projects/7/issues", StringComparison.Ordinal))
        {
            return FakeHandler.Json(_projectIssues);
        }

        if (path.EndsWith("/api/v4/user", StringComparison.Ordinal))
        {
            return FakeHandler.Json("""{"username":"jane.doe"}""");
        }

        if (path.EndsWith("/api/v4/issues", StringComparison.Ordinal))
        {
            return FakeHandler.Json("""[{"id":501,"iid":12,"project_id":7,"title":"Mine","state":"opened","references":{"full":"acme/app#12"}}]""");
        }

        return FakeHandler.Json("[]");
    }

    private static IWritableTaskSource Writable(ISource source) => (IWritableTaskSource)source;

    [Fact]
    public async Task Without_the_switch_the_source_is_read_only()
    {
        var (_, source) = Create(Server, allowChanges: false);

        Assert.IsNotAssignableFrom<IWritableTaskSource>(source);
        Assert.All(await source.GetCollectionsAsync(Ct), c => Assert.True(c.IsReadOnly));
    }

    [Fact]
    public async Task With_the_switch_the_lists_are_writable_and_only_due_dates_are_supported()
    {
        var (_, source) = Create(Server);

        Assert.Equal(TaskChangeKinds.DueDate, Writable(source).SupportedChanges);
        Assert.All(await source.GetCollectionsAsync(Ct), c => Assert.False(c.IsReadOnly));
    }

    [Fact]
    public async Task Setting_a_due_date_finds_the_iid_and_puts_the_day()
    {
        var (handler, source) = Create(Server);

        var result = await Writable(source).SetDueAsync(Key, new DueDate(new DateOnly(2026, 12, 20)), Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.Applied, result.Outcome);
        var put = Assert.Single(handler.Requests, r => r.Method == HttpMethod.Put);
        Assert.Equal("https://gitlab.example.com/api/v4/projects/7/issues/12", put.RequestUri!.ToString());
        Assert.Equal("""{"due_date":"2026-12-20"}""", Body(put));
        Assert.Equal(GitLabTests.Secret, put.Headers.GetValues("PRIVATE-TOKEN").Single());
    }

    [Fact]
    public async Task Clearing_sends_an_empty_due_date()
    {
        var (handler, source) = Create(Server);

        await Writable(source).SetDueAsync(Key, null, Guid.NewGuid(), Ct);

        Assert.Equal("""{"due_date":""}""", Body(Assert.Single(handler.Requests, r => r.Method == HttpMethod.Put)));
    }

    [Fact]
    public async Task A_due_with_a_time_is_sent_as_its_own_day()
    {
        var (handler, source) = Create(Server);

        await Writable(source).SetDueAsync(Key, new DueDateTime(new DateTimeOffset(2026, 12, 20, 23, 30, 0, TimeSpan.FromHours(1))), Guid.NewGuid(), Ct);

        Assert.Equal("""{"due_date":"2026-12-20"}""", Body(Assert.Single(handler.Requests, r => r.Method == HttpMethod.Put)));
    }

    [Fact]
    public async Task An_issue_that_is_no_longer_assigned_is_reported_as_not_found_without_a_write()
    {
        var (handler, source) = Create(r => r.Method == HttpMethod.Get ? FakeHandler.Json("[]") : FakeHandler.Json("{}"));

        var result = await Writable(source).SetDueAsync(Key, null, Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.NotFound, result.Outcome);
        Assert.DoesNotContain(handler.Requests, r => r.Method == HttpMethod.Put);
    }

    [Fact]
    public async Task A_404_on_the_write_is_reported_as_not_found()
    {
        var (_, source) = Create(r => r.Method == HttpMethod.Put ? new HttpResponseMessage(HttpStatusCode.NotFound) : Server(r));

        var result = await Writable(source).SetDueAsync(Key, null, Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.NotFound, result.Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public async Task A_refused_edit_fails_that_change_without_blaming_the_token_or_leaking_the_reply(HttpStatusCode status)
    {
        var (_, source) = Create(r => r.Method == HttpMethod.Put ? FakeHandler.Json("""{"message":"SECRET issue text"}""", status: status) : Server(r));

        var ex = await Assert.ThrowsAsync<SourceException>(() => Writable(source).SetDueAsync(Key, null, Guid.NewGuid(), Ct));

        Assert.IsNotType<SourceAuthException>(ex);
        Assert.DoesNotContain("SECRET", ex.Message + ex.Diagnostics, StringComparison.Ordinal);
        Assert.DoesNotContain(GitLabTests.Secret, ex.Message + ex.Diagnostics, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_403_says_the_token_needs_the_api_scope()
    {
        var (_, source) = Create(r => r.Method == HttpMethod.Put ? new HttpResponseMessage(HttpStatusCode.Forbidden) : Server(r));

        var ex = await Assert.ThrowsAsync<SourceException>(() => Writable(source).SetDueAsync(Key, null, Guid.NewGuid(), Ct));

        Assert.Contains("api scope", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rejected_token_is_an_auth_failure_and_a_slow_down_is_retried_later()
    {
        var (_, rejected) = Create(r => r.Method == HttpMethod.Put ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Server(r));
        await Assert.ThrowsAsync<SourceAuthException>(() => Writable(rejected).SetDueAsync(Key, null, Guid.NewGuid(), Ct));

        var (_, limited) = Create(r => r.Method == HttpMethod.Put ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) : Server(r));
        await Assert.ThrowsAsync<SourceUnavailableException>(() => Writable(limited).SetDueAsync(Key, null, Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task A_missing_project_on_the_lookup_is_reported_as_not_found()
    {
        var (handler, source) = Create(r => r.Method == HttpMethod.Get ? new HttpResponseMessage(HttpStatusCode.NotFound) : Server(r));

        var result = await Writable(source).SetDueAsync(Key, null, Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.NotFound, result.Outcome);
        Assert.DoesNotContain(handler.Requests, r => r.Method == HttpMethod.Put);
    }

    [Fact]
    public async Task A_403_on_the_lookup_fails_that_change_without_blaming_the_token()
    {
        var (_, source) = Create(r => r.Method == HttpMethod.Get ? new HttpResponseMessage(HttpStatusCode.Forbidden) : Server(r));

        var ex = await Assert.ThrowsAsync<SourceException>(() => Writable(source).SetDueAsync(Key, null, Guid.NewGuid(), Ct));

        Assert.IsNotType<SourceAuthException>(ex);
    }

    [Fact]
    public async Task An_unrecognised_item_id_is_not_taken_for_a_merge_request()
    {
        var (handler, source) = Create(Server);

        await Assert.ThrowsAsync<SourceDataException>(() => Writable(source).SetDueAsync(new ItemKey("gl-1", "7", "weird-1"), null, Guid.NewGuid(), Ct));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_merge_request_has_no_due_date_to_change()
    {
        var (handler, source) = Create(Server);

        var ex = await Assert.ThrowsAsync<SourceException>(() => Writable(source).SetDueAsync(new ItemKey("gl-1", "7", "mr-9"), null, Guid.NewGuid(), Ct));

        Assert.Contains("milestone", ex.Message, StringComparison.Ordinal);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("issue-../../x")]
    [InlineData("issue-")]
    [InlineData("issue--5")]
    public async Task An_issue_id_that_is_not_a_number_is_never_used_in_an_address(string itemId)
    {
        var (handler, source) = Create(Server);

        await Assert.ThrowsAsync<SourceDataException>(() => Writable(source).SetDueAsync(new ItemKey("gl-1", "7", itemId), null, Guid.NewGuid(), Ct));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_project_id_that_is_not_a_number_is_never_used_in_an_address()
    {
        var (handler, source) = Create(Server);

        await Assert.ThrowsAsync<SourceDataException>(() => Writable(source).SetDueAsync(new ItemKey("gl-1", "../x", "issue-1"), null, Guid.NewGuid(), Ct));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_task_of_another_source_is_refused()
    {
        var (handler, source) = Create(Server);

        await Assert.ThrowsAsync<SourceException>(() => Writable(source).SetDueAsync(new ItemKey("other", "7", "issue-1"), null, Guid.NewGuid(), Ct));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_write_makes_the_next_pull_ask_gitlab_again()
    {
        var (handler, source) = Create(Server);
        var collection = (await source.GetCollectionsAsync(Ct)).Single();
        await ((ITaskSource)source).SyncTasksAsync(collection, null, Ct);
        var reads = handler.Requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/api/v4/issues", StringComparison.Ordinal));

        await Writable(source).SetDueAsync(Key, null, Guid.NewGuid(), Ct);
        await ((ITaskSource)source).SyncTasksAsync(collection, null, Ct);

        Assert.Equal(reads + 1, handler.Requests.Count(r => r.RequestUri!.AbsolutePath.EndsWith("/api/v4/issues", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_setup_offers_the_switch_off_by_default_and_mentions_the_api_scope()
    {
        using var factory = new GitLabFactory();

        var field = Assert.Single(factory.ConfigSchema.Fields, f => f.Key == GitLabFactory.AllowChangesField);
        Assert.Equal(FieldKind.Bool, field.Kind);
        Assert.Contains("(preview)", field.Label, StringComparison.Ordinal);
        Assert.Contains("api scope", field.Help, StringComparison.Ordinal);
    }
}

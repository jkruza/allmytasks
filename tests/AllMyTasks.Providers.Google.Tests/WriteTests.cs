using System.Net;
using System.Text.Json;
using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using AllMyTasks.Core.Storage;
using AllMyTasks.Core.Sync;

namespace AllMyTasks.Providers.Google.Tests;

public class WriteTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly ItemKey Meeting = new(Setup.SourceId, "cal1", "e1");
    private static readonly DateTimeOffset NewStart = new(2026, 11, 3, 14, 0, 0, TimeSpan.FromHours(1));
    private static readonly TimedEvent Moved = new(NewStart, NewStart.AddHours(1), "Europe/Warsaw");

    private static (FakeHandler Handler, ISource Source) Create(Func<HttpRequestMessage, string, HttpResponseMessage> api, bool allow = true)
    {
        var handler = new FakeHandler();
        handler.Respond = (request, body) => request.RequestUri!.Host is "oauth2.googleapis.com" ? FakeHandler.Json(Setup.Token()) : api(request, body);
        var secrets = new InMemorySecretStore();
        secrets.SetAsync(Setup.SourceId, GoogleAuth.RefreshTokenField, Setup.RefreshToken, Ct).GetAwaiter().GetResult();
        secrets.SetAsync(Setup.SourceId, GoogleAuth.ScopesField, allow ? GoogleAuth.CalendarWriteScope : GoogleAuth.CalendarScope, Ct).GetAwaiter().GetResult();
        var factory = new GoogleFactory(handler, defaultClientId: Setup.ClientId, defaultClientSecret: Setup.ClientSecret);
        var config = new SourceConfig(new Dictionary<string, string>
        {
            [GoogleFactory.CalendarField] = "true",
            [GoogleFactory.AllowChangesField] = allow ? "true" : string.Empty,
        });
        return (handler, factory.Create(Setup.SourceId, "Google", config, secrets, (_, _) => throw new InvalidOperationException("No browser expected."), new ManualTime(Setup.Now)));
    }

    private static HttpResponseMessage Event(string extra = "") =>
        FakeHandler.Json("{\"id\":\"e1\",\"etag\":\"\\\"etag-1\\\"\",\"status\":\"confirmed\",\"updated\":\"2026-10-26T09:30:00.000Z\"" + extra + "}");

    private static IWritableCalendarSource Writable(ISource source) => Assert.IsAssignableFrom<IWritableCalendarSource>(source);

    [Fact]
    public void Writing_is_only_offered_when_the_source_allows_changes()
    {
        var (_, off) = Create((_, _) => Event(), allow: false);
        var (_, on) = Create((_, _) => Event());

        Assert.IsNotType<IWritableCalendarSource>(off, exactMatch: false);
        Assert.IsAssignableFrom<IWritableCalendarSource>(on);
        Assert.IsAssignableFrom<ICalendarSource>(off);
    }

    [Fact]
    public void The_switch_is_a_bool_field_that_is_off_when_missing_and_says_it_is_a_preview()
    {
        using var factory = new GoogleFactory(new FakeHandler(), defaultClientId: Setup.ClientId);

        var field = factory.ConfigSchema.Fields.Single(f => f.Key == GoogleFactory.AllowChangesField);

        Assert.Equal(FieldKind.Bool, field.Kind);
        Assert.False(field.Required);
        Assert.Contains("(preview)", field.Label, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Calendars_are_writable_only_with_the_switch_on_and_a_role_that_can_write()
    {
        const string Page = """
            {"id":"own","summary":"Own","accessRole":"owner","selected":true},
            {"id":"wr","summary":"Shared","accessRole":"writer","selected":true},
            {"id":"rd","summary":"Holidays","accessRole":"reader","selected":true},
            {"id":"fb","summary":"Busy only","accessRole":"freeBusyReader","selected":true}
            """;
        var (_, on) = Create((_, _) => Setup.Page(Page));
        var (_, off) = Create((_, _) => Setup.Page(Page), allow: false);

        var allowed = await on.GetCollectionsAsync(Ct);
        var refused = await off.GetCollectionsAsync(Ct);

        Assert.Equal([false, false, true, true], allowed.Select(c => c.IsReadOnly));
        Assert.All(refused, c => Assert.True(c.IsReadOnly));
    }

    [Fact]
    public async Task Moving_reads_the_event_then_patches_only_start_and_end_conditioned_on_its_etag()
    {
        var (handler, source) = Create((_, _) => Event());

        var result = await Writable(source).RescheduleAsync(Meeting, Moved, "2026-10-26T09:30:00.0000000+00:00", Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.Applied, result.Outcome);
        var calls = handler.ApiRequests.ToList();
        Assert.Equal([HttpMethod.Get, HttpMethod.Patch], calls.Select(c => c.Method));
        var patch = calls[1];
        Assert.Equal("/calendar/v3/calendars/cal1/events/e1", patch.RequestUri!.AbsolutePath);
        Assert.Equal("\"etag-1\"", Assert.Single(patch.Headers.GetValues("If-Match")));
        Assert.Equal("none", Setup.Query(patch, "sendUpdates"));
        Assert.Equal("Bearer " + Setup.AccessToken, patch.Headers.Authorization!.ToString());
        var body = JsonDocument.Parse(handler.Requests.Last().Body).RootElement;
        Assert.Equal(["end", "start"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("2026-11-03T14:00:00+01:00", body.GetProperty("start").GetProperty("dateTime").GetString());
        Assert.Equal("2026-11-03T15:00:00+01:00", body.GetProperty("end").GetProperty("dateTime").GetString());
        Assert.Equal("Europe/Warsaw", body.GetProperty("start").GetProperty("timeZone").GetString());
    }

    [Fact]
    public async Task An_all_day_event_is_moved_with_dates()
    {
        var (handler, source) = Create((_, _) => Event());

        await Writable(source).RescheduleAsync(Meeting, new AllDayEvent(new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 5)), null, Guid.NewGuid(), Ct);

        var body = JsonDocument.Parse(handler.Requests.Last().Body).RootElement;
        Assert.Equal("2026-11-03", body.GetProperty("start").GetProperty("date").GetString());
        Assert.Equal("2026-11-05", body.GetProperty("end").GetProperty("date").GetString());
        Assert.False(body.GetProperty("start").TryGetProperty("dateTime", out _));
    }

    [Fact]
    public async Task Other_attendees_are_sent_the_update_and_a_solo_event_is_not()
    {
        var (withOthers, a) = Create((_, _) => Event(",\"attendees\":[{\"self\":true},{}]"));
        var (alone, b) = Create((_, _) => Event(",\"attendees\":[{\"self\":true}]"));

        await Writable(a).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct);
        await Writable(b).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct);

        Assert.Equal("all", Setup.Query(withOthers.ApiRequests.Last(), "sendUpdates"));
        Assert.Equal("none", Setup.Query(alone.ApiRequests.Last(), "sendUpdates"));
    }

    [Fact]
    public async Task An_event_changed_after_the_user_saw_it_is_a_conflict_and_nothing_is_sent()
    {
        var (handler, source) = Create((_, _) => Event());

        var ex = await Assert.ThrowsAsync<SourceConflictException>(() => Writable(source).RescheduleAsync(Meeting, Moved, "2026-10-25T09:30:00.0000000+00:00", Guid.NewGuid(), Ct));

        Assert.DoesNotContain(handler.ApiRequests, r => r.Method == HttpMethod.Patch);
        Assert.DoesNotContain(Setup.AccessToken, ex.Message + ex.Diagnostics, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_412_from_the_write_is_a_conflict_too()
    {
        var (_, source) = Create((request, _) => request.Method == HttpMethod.Patch ? FakeHandler.Json("{}", HttpStatusCode.PreconditionFailed) : Event());

        await Assert.ThrowsAsync<SourceConflictException>(() => Writable(source).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task Without_a_version_the_check_is_skipped_so_a_retry_overwrites()
    {
        var (handler, source) = Create((_, _) => Event());

        var result = await Writable(source).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.Applied, result.Outcome);
        Assert.Contains(handler.ApiRequests, r => r.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task Repeating_events_are_refused_even_if_the_app_asked()
    {
        var (handler, series) = Create((_, _) => Event(",\"recurrence\":[\"RRULE:FREQ=DAILY\"]"));
        var (_, instance) = Create((_, _) => Event(",\"recurringEventId\":\"base\""));

        await Assert.ThrowsAsync<SourceException>(() => Writable(series).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct));
        await Assert.ThrowsAsync<SourceException>(() => Writable(instance).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct));
        await Assert.ThrowsAsync<SourceException>(() => Writable(instance).RescheduleAsync(Meeting with { RecurrenceId = NewStart }, Moved, null, Guid.NewGuid(), Ct));

        Assert.DoesNotContain(handler.ApiRequests, r => r.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task A_deleted_or_cancelled_event_is_not_found_and_other_sources_are_refused()
    {
        var (_, gone) = Create((_, _) => FakeHandler.Json("{}", HttpStatusCode.NotFound));
        var (_, cancelled) = Create((_, _) => FakeHandler.Json("{\"id\":\"e1\",\"status\":\"cancelled\"}"));
        var (_, other) = Create((_, _) => Event());

        Assert.Equal(WriteOutcome.NotFound, (await Writable(gone).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct)).Outcome);
        Assert.Equal(WriteOutcome.NotFound, (await Writable(cancelled).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct)).Outcome);
        await Assert.ThrowsAsync<SourceException>(() => Writable(other).RescheduleAsync(Meeting with { SourceId = "elsewhere" }, Moved, null, Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task A_refused_write_says_to_sign_in_again_and_does_not_leak_the_token()
    {
        var (_, source) = Create((request, _) => request.Method == HttpMethod.Patch ? FakeHandler.Json("{\"error\":{\"errors\":[{\"reason\":\"insufficientPermissions\"}]}}", HttpStatusCode.Forbidden) : Event());

        var ex = await Assert.ThrowsAsync<SourceException>(() => Writable(source).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct));

        Assert.IsNotType<SourceAuthException>(ex, exactMatch: false);
        Assert.Contains("sign in again", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Setup.AccessToken, ex.Message + ex.Diagnostics, StringComparison.Ordinal);
    }

    [Fact]
    public void A_saved_sign_in_covers_only_what_it_was_given()
    {
        string[] readOnly = [.. GoogleAuth.CalendarScope.Split(' '), GoogleAuth.TasksScope];
        string[] write = [.. GoogleAuth.CalendarWriteScope.Split(' '), GoogleAuth.TasksScope];

        // A sign-in from before scopes were recorded was the read-only one.
        Assert.True(GoogleAuth.Covers(null, readOnly));
        Assert.False(GoogleAuth.Covers(null, write));
        Assert.True(GoogleAuth.Covers(GoogleAuth.CalendarWriteScope + " " + GoogleAuth.TasksScope, readOnly));
        Assert.True(GoogleAuth.Covers(GoogleAuth.CalendarWriteScope + " " + GoogleAuth.TasksScope, write));
        Assert.False(GoogleAuth.Covers(GoogleAuth.CalendarScope, write));
    }

    [Fact]
    public async Task Switching_changes_on_asks_for_a_new_sign_in_instead_of_using_the_read_only_token()
    {
        var handler = new FakeHandler();
        handler.Respond = (_, _) => FakeHandler.Json(Setup.Token());
        var secrets = new InMemorySecretStore();
        await secrets.SetAsync(Setup.SourceId, GoogleAuth.RefreshTokenField, Setup.RefreshToken, Ct);
        await secrets.SetAsync(Setup.SourceId, GoogleAuth.ScopesField, GoogleAuth.CalendarScope, Ct);
        var factory = new GoogleFactory(handler, defaultClientId: Setup.ClientId, defaultClientSecret: Setup.ClientSecret);
        var config = new SourceConfig(new Dictionary<string, string> { [GoogleFactory.CalendarField] = "true", [GoogleFactory.AllowChangesField] = "true" });
        var source = factory.Create(Setup.SourceId, "Google", config, secrets, (_, _) => throw new InvalidOperationException("browser opened"), new ManualTime(Setup.Now));

        // The saved sign-in is dropped and the browser is asked for; here the browser launcher throws, which proves it was tried.
        await Assert.ThrowsAnyAsync<Exception>(() => source.GetCollectionsAsync(Ct));

        Assert.Null(await secrets.GetAsync(Setup.SourceId, GoogleAuth.RefreshTokenField, Ct));
    }
}

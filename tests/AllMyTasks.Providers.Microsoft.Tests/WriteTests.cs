using System.Net;
using System.Text.Json;
using AllMyTasks.Core.Calendar;
using AllMyTasks.Core.Model;
using AllMyTasks.Core.Providers;
using AllMyTasks.Core.Storage;
using AllMyTasks.Core.Sync;

namespace AllMyTasks.Providers.Microsoft.Tests;

public class WriteTests
{
    private static readonly CancellationToken Ct = TestContext.Current.CancellationToken;
    private static readonly ItemKey Meeting = new(Setup.SourceId, "cal1", "e1");
    private static readonly DateTimeOffset NewStart = new(2026, 11, 3, 14, 0, 0, TimeSpan.FromHours(1));
    private static readonly TimedEvent Moved = new(NewStart, NewStart.AddHours(1), "Europe/Warsaw");

    private static (FakeHandler Handler, MicrosoftSource Source) Create(Func<HttpRequestMessage, string, HttpResponseMessage> graph, bool allow = true)
    {
        var handler = new FakeHandler();
        handler.Respond = (request, body) => request.RequestUri!.Host == "login.microsoftonline.com" ? FakeHandler.Json(Setup.Token()) : graph(request, body);
        var secrets = new InMemorySecretStore();
        secrets.SetAsync(Setup.SourceId, MicrosoftAuth.RefreshTokenField, Setup.RefreshToken, Ct).GetAwaiter().GetResult();
        secrets.SetAsync(Setup.SourceId, MicrosoftAuth.ScopesField, allow ? "User.Read Calendars.ReadWrite" : "User.Read Calendars.Read", Ct).GetAwaiter().GetResult();
        var factory = new MicrosoftFactory(handler, displayZone: Setup.Warsaw, defaultClientId: Setup.ClientId);
        var config = new SourceConfig(new Dictionary<string, string>
        {
            [MicrosoftFactory.CalendarField] = "true",
            [MicrosoftFactory.AllowChangesField] = allow ? "true" : string.Empty,
        });
        return (handler, factory.Create(Setup.SourceId, "Microsoft", config, secrets, (_, _) => throw new InvalidOperationException("No browser expected."), new ManualTime(Setup.Now)));
    }

    private static HttpResponseMessage Event(string type = "singleInstance", string modified = "2026-10-26T09:30:00.0000000Z") =>
        FakeHandler.Json("{\"id\":\"e1\",\"type\":\"" + type + "\",\"isOrganizer\":true,\"lastModifiedDateTime\":\"" + modified + "\",\"originalStartTimeZone\":\"W. Europe Standard Time\"}");

    private static IWritableCalendarSource Writable(ISource source) => Assert.IsAssignableFrom<IWritableCalendarSource>(source);

    [Fact]
    public void Writing_is_only_offered_when_the_source_allows_changes_and_never_for_to_do()
    {
        var (_, off) = Create((_, _) => Event(), allow: false);
        var (_, on) = Create((_, _) => Event());

        Assert.IsNotType<IWritableCalendarSource>(off, exactMatch: false);
        Assert.IsAssignableFrom<IWritableCalendarSource>(on);
        Assert.IsNotType<IWritableTaskSource>(on, exactMatch: false);
    }

    [Fact]
    public void The_switch_is_a_bool_field_that_is_off_when_missing_and_says_it_is_a_preview()
    {
        using var factory = new MicrosoftFactory(new FakeHandler(), defaultClientId: Setup.ClientId);

        var field = factory.ConfigSchema.Fields.Single(f => f.Key == MicrosoftFactory.AllowChangesField);

        Assert.Equal(FieldKind.Bool, field.Kind);
        Assert.False(field.Required);
        Assert.Contains("(preview)", field.Label, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Calendars_are_writable_only_with_the_switch_on_and_edit_rights()
    {
        const string Calendars = """{"value":[{"id":"mine","name":"Mine","canEdit":true},{"id":"holidays","name":"Holidays","canEdit":false}]}""";
        var (_, on) = Create((_, _) => FakeHandler.Json(Calendars));
        var (_, off) = Create((_, _) => FakeHandler.Json(Calendars), allow: false);

        var writable = (await on.GetCollectionsAsync(Ct)).ToDictionary(c => c.Id, c => !c.IsReadOnly);
        var readOnly = await off.GetCollectionsAsync(Ct);

        Assert.True(writable["mine"]);
        Assert.False(writable["holidays"]);
        Assert.All(readOnly, c => Assert.True(c.IsReadOnly));
    }

    [Fact]
    public async Task A_move_reads_the_event_then_patches_only_the_times_in_the_event_zone()
    {
        var (handler, source) = Create((_, _) => Event());

        var result = await Writable(source).RescheduleAsync(Meeting, Moved, "2026-10-26T09:30:00.0000000+00:00", Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.Applied, result.Outcome);
        var calls = handler.Requests.Where(r => r.Request.RequestUri!.Host == "graph.microsoft.com").ToList();
        Assert.Equal([HttpMethod.Get, HttpMethod.Patch], calls.Select(c => c.Request.Method));
        Assert.EndsWith("/me/events/e1", calls[1].Request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
        using var body = JsonDocument.Parse(calls[1].Body);
        Assert.Equal("2026-11-03T14:00:00", body.RootElement.GetProperty("start").GetProperty("dateTime").GetString());
        Assert.Equal("Europe/Warsaw", body.RootElement.GetProperty("start").GetProperty("timeZone").GetString());
        Assert.Equal("2026-11-03T15:00:00", body.RootElement.GetProperty("end").GetProperty("dateTime").GetString());
        Assert.Equal(["end", "isAllDay", "start"], body.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.False(body.RootElement.GetProperty("isAllDay").GetBoolean());
    }

    [Fact]
    public void An_all_day_move_is_midnight_to_midnight_in_the_zone_the_event_has()
    {
        var patch = WritableMicrosoftSource.Patch(new AllDayEvent(new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 5)), "W. Europe Standard Time");
        var unknown = WritableMicrosoftSource.Patch(new AllDayEvent(new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 4)), null);

        Assert.True(patch.IsAllDay);
        Assert.Equal("2026-11-03T00:00:00", patch.Start!.DateTime);
        Assert.Equal("2026-11-05T00:00:00", patch.End!.DateTime);
        Assert.Equal("W. Europe Standard Time", patch.Start.TimeZone);
        Assert.Equal("UTC", unknown.Start!.TimeZone);
    }

    [Fact]
    public async Task A_changed_event_is_a_conflict_and_nothing_is_written()
    {
        var (handler, source) = Create((_, _) => Event(modified: "2026-10-26T11:00:00.0000000Z"));

        await Assert.ThrowsAsync<SourceConflictException>(() =>
            Writable(source).RescheduleAsync(Meeting, Moved, "2026-10-26T09:30:00.0000000+00:00", Guid.NewGuid(), Ct));

        Assert.DoesNotContain(handler.Requests, r => r.Request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task Without_a_base_version_the_check_is_skipped()
    {
        var (_, source) = Create((_, _) => Event(modified: "2026-10-26T11:00:00.0000000Z"));

        var result = await Writable(source).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.Applied, result.Outcome);
    }

    [Fact]
    public async Task The_whole_series_is_refused_without_writing()
    {
        var (handler, source) = Create((_, _) => Event(type: "seriesMaster"));

        var ex = await Assert.ThrowsAsync<SourceException>(() => Writable(source).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct));

        Assert.Contains("repeating series", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(handler.Requests, r => r.Request.Method == HttpMethod.Patch);
    }

    [Theory]
    [InlineData("occurrence")]
    [InlineData("exception")]
    public async Task One_occurrence_or_exception_of_a_series_is_moved_by_its_own_id(string type)
    {
        var (handler, source) = Create((_, _) => Event(type: type));

        var result = await Writable(source).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct);

        Assert.Equal(WriteOutcome.Applied, result.Outcome);
        var patch = Assert.Single(handler.Requests, r => r.Request.Method == HttpMethod.Patch);
        Assert.EndsWith("/me/events/e1", patch.Request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_attendee_event_that_the_user_does_not_organise_is_refused()
    {
        var (handler, source) = Create((_, _) => FakeHandler.Json("""{"id":"e1","type":"singleInstance","isOrganizer":false,"attendees":[{"type":"required"}],"lastModifiedDateTime":"2026-10-26T09:30:00Z"}"""));

        var ex = await Assert.ThrowsAsync<SourceException>(() => Writable(source).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct));

        Assert.Contains("organiser", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(handler.Requests, r => r.Request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task A_missing_or_cancelled_event_is_not_found()
    {
        var (_, gone) = Create((_, _) => new HttpResponseMessage(HttpStatusCode.NotFound));
        var (_, cancelled) = Create((_, _) => FakeHandler.Json("""{"id":"e1","type":"singleInstance","isCancelled":true}"""));

        Assert.Equal(WriteOutcome.NotFound, (await Writable(gone).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct)).Outcome);
        Assert.Equal(WriteOutcome.NotFound, (await Writable(cancelled).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct)).Outcome);
    }

    [Fact]
    public async Task A_vanished_event_at_write_time_is_not_found()
    {
        var (_, source) = Create((request, _) => request.Method == HttpMethod.Patch ? new HttpResponseMessage(HttpStatusCode.NotFound) : Event());

        Assert.Equal(WriteOutcome.NotFound, (await Writable(source).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct)).Outcome);
    }

    [Fact]
    public async Task A_refused_write_fails_that_change_with_a_plain_message_and_is_not_an_auth_failure()
    {
        var (_, source) = Create((request, _) => request.Method == HttpMethod.Patch ? FakeHandler.Json("""{"error":{"code":"ErrorAccessDenied","message":"secret event text"}}""", HttpStatusCode.Forbidden) : Event());

        var ex = await Assert.ThrowsAsync<SourceException>(() => Writable(source).RescheduleAsync(Meeting, Moved, null, Guid.NewGuid(), Ct));

        Assert.IsNotType<SourceAuthException>(ex, exactMatch: false);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", ex.Diagnostics ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_from_another_source_is_refused_without_a_request()
    {
        var (handler, source) = Create((_, _) => Event());

        await Assert.ThrowsAsync<SourceException>(() => Writable(source).RescheduleAsync(new ItemKey("other", "cal1", "e1"), Moved, null, Guid.NewGuid(), Ct));

        Assert.DoesNotContain(handler.Requests, r => r.Request.RequestUri!.Host == "graph.microsoft.com");
    }

    [Fact]
    public async Task The_write_scope_is_asked_for_when_changes_are_allowed_and_an_old_read_only_sign_in_is_replaced()
    {
        var secrets = new InMemorySecretStore();
        await secrets.SetAsync(Setup.SourceId, MicrosoftAuth.RefreshTokenField, "old_refresh", Ct);
        Uri? opened = null;
        var handler = new FakeHandler();
        handler.Respond = (request, _) => request.RequestUri!.Host == "login.microsoftonline.com" ? FakeHandler.Json(Setup.Token("new_refresh")) : FakeHandler.Json("""{"value":[]}""");
        BrowserLauncher browser = async (address, ct) =>
        {
            opened = address;
            var query = address.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
            using var http = new HttpClient();
            using var response = await http.GetAsync($"{query["redirect_uri"]}?code=abc&state={Uri.EscapeDataString(query["state"])}", ct);
        };
        using var factory = new MicrosoftFactory(handler, defaultClientId: Setup.ClientId);
        var config = new SourceConfig(new Dictionary<string, string> { [MicrosoftFactory.CalendarField] = "true", [MicrosoftFactory.AllowChangesField] = "true" });
        using var source = factory.Create(Setup.SourceId, "Microsoft", config, secrets, browser, new ManualTime(Setup.Now));

        await source.GetCollectionsAsync(Ct);

        Assert.NotNull(opened);
        Assert.Contains("Calendars.ReadWrite", Uri.UnescapeDataString(opened.Query), StringComparison.Ordinal);
        Assert.DoesNotContain("Tasks.ReadWrite", Uri.UnescapeDataString(opened.Query), StringComparison.Ordinal);
        Assert.Equal("new_refresh", await secrets.GetAsync(Setup.SourceId, MicrosoftAuth.RefreshTokenField, Ct));
        Assert.Contains("Calendars.ReadWrite", await secrets.GetAsync(Setup.SourceId, MicrosoftAuth.ScopesField, Ct), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "Calendars.Read Tasks.Read", true)]
    [InlineData(null, "Calendars.ReadWrite", false)]
    [InlineData("User.Read Calendars.ReadWrite", "Calendars.Read", true)]
    [InlineData("User.Read Calendars.Read", "Calendars.ReadWrite", false)]
    public void Covers_compares_the_saved_sign_in_with_what_is_needed(string? saved, string needed, bool expected) =>
        Assert.Equal(expected, MicrosoftAuth.Covers(saved, needed.Split(' ')));
}

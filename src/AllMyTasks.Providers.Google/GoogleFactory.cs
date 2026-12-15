using System.Reflection;
using AllMyTasks.Core.About;
using AllMyTasks.Core.Providers;
using AllMyTasks.Core.Storage;
using AllMyTasks.Core.Sync;
using Microsoft.Extensions.Logging;

namespace AllMyTasks.Providers.Google;

/// <summary>
/// Creates <c>google</c> sources: one Google account with Google Calendar, Google Tasks, or both. Sign-in happens in the browser
/// on the first sync; only the refresh token is kept, in the secret store.
/// </summary>
public sealed class GoogleFactory(
    HttpMessageHandler? handler = null,
    ILogger? logger = null,
    string? defaultClientId = null,
    string? defaultClientSecret = null) : ISourceFactory, IBuiltInClientInfo, IDisposable
{
    public const string ClientIdField = "clientId";
    public const string ClientSecretField = "clientSecret";
    public const string CalendarField = "calendar";
    public const string TasksField = "tasks";
    public const string AllowChangesField = "allowChanges";
    public const string AllowTaskChangesField = "allowTaskChanges";

    private readonly HttpMessageHandler _handler = handler ?? GoogleClient.CreateDefaultHandler();
    private readonly bool _ownsHandler = handler is null;
    private readonly string? _defaultClientId = defaultClientId ?? BuiltIn("GoogleClientId");
    private readonly string? _defaultClientSecret = defaultClientSecret ?? BuiltIn("GoogleClientSecret");

    public string ClientProvider => "Google";

    public ClientStatus BuiltInClientStatus => ClientStatusRules.From(_defaultClientId, _defaultClientSecret, requiresSecret: true);

    public string Kind => GoogleSource.KindName;

    public string DisplayName => "Google (Calendar, Tasks)";

    public SourceConfigSchema ConfigSchema => new(
    [
        new SourceConfigField(
            ClientIdField,
            "OAuth client ID",
            FieldKind.Text,
            Required: !HasBuiltInClient,
            Help: HasBuiltInClient
                ? "This build includes a Google client. Leave blank to use it, or enter the client ID of your own Desktop-app client (docs/oauth-setup.md)."
                : "This build of the app has no Google client built in, so enter your own: create a \"Desktop app\" OAuth client in your Google Cloud project, enable the Calendar and Tasks APIs, and paste its client ID. Step by step: docs/oauth-setup.md."),
        new SourceConfigField(
            ClientSecretField,
            "OAuth client secret",
            FieldKind.Password,
            Required: !HasBuiltInClient,
            Help: "The secret of the same client; leave blank to keep the stored one when editing. Google does not treat a desktop client's secret as confidential; it is stored in your system keyring anyway."),
        new SourceConfigField(CalendarField, "Google Calendar", FieldKind.Bool, Help: "Leave both switches off to read both calendars and tasks."),
        new SourceConfigField(TasksField, "Google Tasks", FieldKind.Bool),
        new SourceConfigField(
            AllowChangesField,
            "Allow All My Tasks to move events in Google Calendar (preview)",
            FieldKind.Bool,
            Help: "Preview of write support. Off by default: the app only reads. When on, you are asked once more to sign in so Google can give the app permission to change events; the app then only moves events you pick, never creates, edits or deletes them. Google Tasks has its own switch."),
        new SourceConfigField(
            AllowTaskChangesField,
            "Allow All My Tasks to complete and re-date tasks in Google Tasks (preview)",
            FieldKind.Bool,
            Help: "Preview of write support. Off by default: the app only reads. When on, you are asked once more to sign in so Google can give the app permission to change tasks; the app then only marks tasks done or open again and changes their due date (Google keeps only the day), never creates, edits or deletes them."),
        new SourceConfigField(SyncScheduler.IntervalKey, "Refresh every (minutes)", FieldKind.Number, Help: "Leave blank for 15. After you save, a browser window opens to sign in to your Google account."),
    ],
    HasBuiltInClient
        ? "A Google account. After you save, a browser window opens to sign in; the app only reads Calendar and Tasks unless you switch on moving events or changing tasks."
        : "A Google account, and your own Desktop-app OAuth client from Google Cloud because this build has none built in (see docs/oauth-setup.md). A browser window opens to sign in.");

    private bool HasBuiltInClient => !string.IsNullOrWhiteSpace(_defaultClientId);

    public void Dispose()
    {
        if (_ownsHandler)
        {
            _handler.Dispose();
        }
    }

    public ISource Create(string sourceId, string displayName, SourceConfig config, ISecretStore secrets)
        => Create(sourceId, displayName, config, secrets, GoogleAuth.OpenWithShellAsync);

    internal GoogleSource Create(string sourceId, string displayName, SourceConfig config, ISecretStore secrets, BrowserLauncher openBrowser, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(secrets);
        var calendar = IsOn(config.Get(CalendarField));
        var tasks = IsOn(config.Get(TasksField));
        if (!calendar && !tasks)
        {
            calendar = tasks = true;
        }

        var allowChanges = calendar && IsOn(config.Get(AllowChangesField));
        var allowTaskChanges = tasks && IsOn(config.Get(AllowTaskChangesField));
        string[] scopes =
        [
            .. calendar ? new[] { allowChanges ? GoogleAuth.CalendarWriteScope : GoogleAuth.CalendarScope } : [],
            .. tasks ? new[] { allowTaskChanges ? GoogleAuth.TasksWriteScope : GoogleAuth.TasksScope } : [],
        ];
        var ownId = config.Get(ClientIdField) is { Length: > 0 } own ? own.Trim() : null;

        // A client id of the user's own comes with the user's own secret; the built-in secret belongs to the built-in id.
        async Task<string?> ClientSecret(CancellationToken ct) =>
            ownId is null ? _defaultClientSecret : await secrets.GetAsync(sourceId, ClientSecretField, ct).ConfigureAwait(false);

        var auth = new GoogleAuth(_handler, sourceId, secrets, ownId ?? _defaultClientId, ClientSecret, scopes, openBrowser, time);
        var client = new GoogleClient(_handler, auth.GetAccessTokenAsync, auth.Invalidate);
        return allowChanges || allowTaskChanges
            ? new WritableGoogleSource(sourceId, displayName, client, auth, calendar, tasks, allowChanges, allowTaskChanges, logger, time)
            : new GoogleSource(sourceId, displayName, client, auth, calendar, tasks, logger, time);
    }

    private static bool IsOn(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private static string? BuiltIn(string key) =>
        typeof(GoogleFactory).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value;
}

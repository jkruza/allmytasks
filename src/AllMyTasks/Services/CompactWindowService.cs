using AllMyTasks.Core.Changes;
using AllMyTasks.Core.Settings;
using AllMyTasks.Core.Sync;
using AllMyTasks.ViewModels;
using AllMyTasks.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace AllMyTasks.Services;

/// <summary>Where the compact window was last, saved under <c>view.compact</c> in pixels.</summary>
public sealed record CompactState(double X, double Y, double Width, double Height);

/// <summary>
/// Opens, places and refreshes the compact upcoming window (docs/design/compact-upcoming-window.md). One window at a
/// time, in the same process; it follows the same change notifications as the main window.
/// </summary>
internal sealed class CompactWindowService : IDisposable
{
    private const string _stateKey = "view.compact";

    private readonly CompactUpcomingViewModel _model;
    private readonly SettingsService _settings;
    private readonly ViewStateStore _state;
    private readonly Window _main;
    private readonly SyncEngine _engine;
    private readonly TaskChangeService _changes;
    private readonly ITimer _timer;
    private CompactUpcomingWindow? _window;
    private bool _hiddenByMain;
    private int _refreshing;

    public CompactWindowService(CompactUpcomingViewModel model, SettingsService settings, ViewStateStore state, Window main, SyncEngine engine, TaskChangeService changes, TimeProvider clock)
    {
        _model = model;
        _settings = settings;
        _state = state;
        _main = main;
        _engine = engine;
        _changes = changes;
        _settings.Changed += OnSettingsChanged;
        _engine.SourceSynced += OnDataChanged;
        _changes.Changed += OnDataChanged;
        main.Activated += (_, _) => OnMainFocus(true);
        main.Deactivated += (_, _) => OnMainFocus(false);

        // The "Now" marker and past entries move with the clock, so refresh once a minute while the window is open.
        _timer = clock.CreateTimer(_ => OnDataChanged(null, EventArgs.Empty), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }

    public bool IsOpen => _window is not null;

    /// <summary>Opens the window, or closes it when it is already open.</summary>
    public void Toggle()
    {
        if (_window is { } open)
        {
            open.Close();
            return;
        }

        _ = OpenAsync();
    }

    public void Dispose()
    {
        _timer.Dispose();
        _settings.Changed -= OnSettingsChanged;
        _engine.SourceSynced -= OnDataChanged;
        _changes.Changed -= OnDataChanged;
    }

    private async Task OpenAsync()
    {
        var saved = await _state.LoadAsync<CompactState>(_stateKey);
        await RefreshAsync();
        if (_window is not null)
        {
            return;
        }

        var window = new CompactUpcomingWindow { DataContext = _model };
        ApplyOptions(window);
        var screens = _main.Screens.All.Select(s => new Area(s.WorkingArea.X, s.WorkingArea.Y, s.WorkingArea.Width, s.WorkingArea.Height)).ToList();
        if (WindowBounds.Restore(saved is null ? null : new Area(saved.X, saved.Y, saved.Width, saved.Height), screens) is { } bounds)
        {
            var scale = _main.Screens.Primary?.Scaling ?? 1;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint((int)bounds.X, (int)bounds.Y);
            window.Width = bounds.Width / scale;
            window.Height = bounds.Height / scale;
        }

        window.Closing += (_, _) => Remember(window);
        window.Closed += (_, _) =>
        {
            _window = null;
            _hiddenByMain = false;
        };
        _window = window;
        window.Show();
    }

    private void Remember(Window window)
    {
        if (window.WindowState != WindowState.Normal)
        {
            return;
        }

        var scale = window.RenderScaling;
        _ = _state.SaveAsync(_stateKey, new CompactState(window.Position.X, window.Position.Y, window.Bounds.Width * scale, window.Bounds.Height * scale));
    }

    private void ApplyOptions(Window window)
    {
        var current = _settings.Current;
        window.Topmost = current.CompactAlwaysOnTop;
        window.Opacity = Math.Clamp(current.CompactOpacityPercent, 40, 100) / 100.0;
    }

    private void OnSettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (_window is { } window)
            {
                ApplyOptions(window);
                _ = RefreshAsync();
            }
        });

    private void OnDataChanged(object? sender, EventArgs e)
    {
        if (_window is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() => _ = RefreshAsync());
    }

    private async Task RefreshAsync()
    {
        // A refresh already running will read the latest data; skip the extra one.
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            return;
        }

        try
        {
            await _model.LoadAsync();
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    private void OnMainFocus(bool focused)
    {
        if (_window is not { } window)
        {
            return;
        }

        if (focused && _settings.Current.CompactHideWhenMainFocused && window.IsVisible)
        {
            _hiddenByMain = true;
            window.Hide();
        }
        else if (!focused && _hiddenByMain)
        {
            _hiddenByMain = false;
            window.Show();
        }
    }
}

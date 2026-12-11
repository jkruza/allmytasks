using AllMyTasks.Core.Settings;
using AllMyTasks.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AllMyTasks.Views;

public sealed partial class MainWindow : Window
{
    private IInputElement? _beforePalette;

    public MainWindow()
    {
        InitializeComponent();

        // The splitter changes the column; remember the width when the drag (or an arrow key press) ends.
        DetailsSplitter.DragCompleted += (_, _) => RememberPaneWidth();
        DetailsSplitter.KeyUp += (_, _) => RememberPaneWidth();

        // A narrower window must not squeeze the view below its minimum, so re-fit the pane.
        BodyGrid.SizeChanged += (_, _) => ApplyPaneWidth();
    }

    private async void OnViewRelease(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        // The address is checked in Core: it must be a release page of this repository.
        if (DataContext is CalendarShellViewModel { Update.Url: { } url } && Uri.TryCreate(url, UriKind.Absolute, out var uri) && Launcher is { } launcher)
        {
            await launcher.LaunchUriAsync(uri);
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is CalendarShellViewModel shell)
        {
            // Move focus into the pane when it opens so keyboard and screen reader users land in it.
            shell.Palette.FocusRequested += (_, _) =>
            {
                _beforePalette ??= FocusManager?.GetFocusedElement();
                Dispatcher.UIThread.Post(() =>
                {
                    PaletteBox.Focus();
                    PaletteBox.SelectAll();
                });
            };
            shell.Palette.PropertyChanged += (_, args) =>
            {
                // Focus goes back to where it was when the palette closes.
                if (args.PropertyName == nameof(PaletteViewModel.IsOpen) && !shell.Palette.IsOpen)
                {
                    var previous = _beforePalette;
                    _beforePalette = null;
                    Dispatcher.UIThread.Post(() => (previous ?? this).Focus());
                }
            };
            shell.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is nameof(CalendarShellViewModel.IsDetailsOpen) or nameof(CalendarShellViewModel.DetailsWidth))
                {
                    ApplyPaneWidth();
                }

                if (args.PropertyName == nameof(CalendarShellViewModel.SelectedDetails) && shell.IsDetailsOpen)
                {
                    Dispatcher.UIThread.Post(() => CloseDetailsButton.Focus());
                }
            };

            ApplyPaneWidth();
        }
    }

    // Column 0 is the view, column 2 the details pane. The pane column is 0 wide while the pane is closed.
    private void ApplyPaneWidth()
    {
        if (DataContext is not CalendarShellViewModel shell)
        {
            return;
        }

        var view = BodyGrid.ColumnDefinitions[0];
        var pane = BodyGrid.ColumnDefinitions[2];
        if (!shell.IsDetailsOpen)
        {
            view.MinWidth = 0;
            pane.MinWidth = 0;
            pane.MaxWidth = double.PositiveInfinity;
            pane.Width = new GridLength(0);
            return;
        }

        var available = BodyGrid.Bounds.Width;
        var width = DetailsPaneWidth.Clamp(shell.DetailsWidth, available);
        view.MinWidth = DetailsPaneWidth.MinimumContent;
        pane.MinWidth = DetailsPaneWidth.Minimum;
        pane.MaxWidth = DetailsPaneWidth.Clamp(DetailsPaneWidth.Maximum, available);
        pane.Width = new GridLength(width);
    }

    private void RememberPaneWidth()
    {
        if (DataContext is CalendarShellViewModel { IsDetailsOpen: true } shell)
        {
            shell.SetDetailsWidth(BodyGrid.ColumnDefinitions[2].ActualWidth, BodyGrid.Bounds.Width);
        }
    }

    private async void OnPaletteKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not CalendarShellViewModel { Palette: var palette })
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Escape:
                palette.Close();
                break;
            case Key.Down:
                palette.Move(1);
                break;
            case Key.Up:
                palette.Move(-1);
                break;
            case Key.Enter:
                await palette.RunSelectedAsync();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private async void OnPaletteTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is CalendarShellViewModel { Palette: var palette } && PaletteList.SelectedItem is PaletteRow row)
        {
            await palette.RunAsync(row);
        }
    }

    // A click outside the panel closes the palette; a click inside it must not.
    private void OnPaletteBackdropPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.Handled && DataContext is CalendarShellViewModel shell)
        {
            shell.Palette.Close();
        }
    }

    private void OnPalettePanelPressed(object? sender, PointerPressedEventArgs e) => e.Handled = true;

    // Keyboard shortcuts: Ctrl+K (Cmd+K) command palette, Ctrl+F (Cmd+F) search, T today, D/W/M/U/A switch view, ←/→ previous/next, R refresh.
    // All but search are ignored while typing in a text box.
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.K && (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta) && DataContext is CalendarShellViewModel palette)
        {
            palette.OpenPaletteCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (!e.Handled && e.Key == Key.F && (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta) && DataContext is CalendarShellViewModel searching)
        {
            searching.OpenSearchCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (!e.Handled && e.Key == Key.U && e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && DataContext is CalendarShellViewModel compact)
        {
            compact.ToggleCompactWindow?.Invoke();
            e.Handled = true;
            return;
        }

        if (e.Handled || e.Source is TextBox || DataContext is not CalendarShellViewModel shell || e.KeyModifiers != KeyModifiers.None)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Escape when shell.IsDetailsOpen:
                shell.CloseDetailsCommand.Execute(null);
                break;
            case Key.Escape when shell.IsSearching:
                shell.CloseSearch();
                break;
            case Key.T:
                shell.GoTodayCommand.Execute(null);
                break;
            case Key.D:
                shell.SetModeCommand.Execute(ViewMode.Day);
                break;
            case Key.W:
                shell.SetModeCommand.Execute(ViewMode.Week);
                break;
            case Key.M:
                shell.SetModeCommand.Execute(ViewMode.Month);
                break;
            case Key.U:
                shell.SetModeCommand.Execute(ViewMode.Upcoming);
                break;
            case Key.I:
                shell.SetModeCommand.Execute(ViewMode.Inbox);
                break;
            case Key.A:
                shell.SetModeCommand.Execute(ViewMode.Tasks);
                break;
            case Key.Left:
                shell.PreviousCommand.Execute(null);
                break;
            case Key.Right:
                shell.NextCommand.Execute(null);
                break;
            case Key.R:
                _ = shell.RefreshAsync();
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}

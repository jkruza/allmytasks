using System.Collections.ObjectModel;
using AllMyTasks.Core.Commands;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AllMyTasks.ViewModels;

/// <summary>One line of the palette: a result and, for the first of its group, the group's name.</summary>
public sealed class PaletteRow(PaletteCommand command, string? groupLabel)
{
    public PaletteCommand Command { get; } = command;

    public string Title => Command.Title;

    public string Detail => Command.Detail ?? string.Empty;

    public bool HasDetail => !string.IsNullOrEmpty(Command.Detail);

    public string GroupLabel { get; } = groupLabel ?? string.Empty;

    public bool IsGroupStart => groupLabel is not null;

    public string Spoken => string.IsNullOrEmpty(Command.Detail) ? Command.Title : $"{Command.Title}, {Command.Detail}";
}

/// <summary>
/// The command palette (Ctrl+K): a text box and a list of results. What the results are is decided by the
/// <c>find</c> callback; see docs/design/command-palette.md.
/// </summary>
public sealed partial class PaletteViewModel(
    Func<string, CancellationToken, Task<IReadOnlyList<PaletteCommand>>> find,
    Func<string, Task> remember) : ViewModelBase, IDisposable
{
    private CancellationTokenSource? _searching;

    public ObservableCollection<PaletteRow> Results { get; } = [];

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    public partial string Query { get; set; } = string.Empty;

    [ObservableProperty]
    public partial int SelectedIndex { get; set; } = -1;

    /// <summary>What to tell the user when there is nothing to list.</summary>
    [ObservableProperty]
    public partial string Hint { get; set; } = string.Empty;

    public bool HasHint => Hint.Length > 0;

    /// <summary>What a screen reader should say about the selected result; a live region shows it.</summary>
    [ObservableProperty]
    public partial string Announcement { get; set; } = string.Empty;

    /// <summary>Raised when the window should move focus into the text box.</summary>
    public event EventHandler? FocusRequested;

    /// <summary>
    /// Raised when the palette closes. <c>true</c> means it was cancelled (Esc, a click outside), so focus should go back to
    /// where it was; <c>false</c> means a result ran, which may have moved focus itself.
    /// </summary>
    public event EventHandler<bool>? Closed;

    partial void OnSelectedIndexChanged(int value) =>
        Announcement = value >= 0 && value < Results.Count ? $"{Results[value].Spoken}, {value + 1} of {Results.Count}" : string.Empty;

    partial void OnHintChanged(string value) => OnPropertyChanged(nameof(HasHint));

    partial void OnQueryChanged(string value)
    {
        if (IsOpen)
        {
            _ = RefreshAsync();
        }
    }

    public void Dispose()
    {
        _searching?.Cancel();
        _searching?.Dispose();
    }

    /// <summary>Opens the palette with an empty box, or just refocuses the box when it is already open.</summary>
    public void Open()
    {
        if (!IsOpen)
        {
            IsOpen = true;
            Query = string.Empty;
            _ = RefreshAsync();
        }

        FocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Cancels the palette; focus returns to where it was.</summary>
    [RelayCommand]
    public void Close() => Close(cancelled: true);

    private void Close(bool cancelled)
    {
        _searching?.Cancel();
        IsOpen = false;
        Results.Clear();
        SelectedIndex = -1;
        Closed?.Invoke(this, cancelled);
    }

    /// <summary>Moves the selection by <paramref name="delta"/> rows, wrapping round at both ends.</summary>
    public void Move(int delta)
    {
        if (Results.Count == 0)
        {
            return;
        }

        SelectedIndex = (Math.Max(SelectedIndex, 0) + delta + Results.Count) % Results.Count;
    }

    /// <summary>Closes the palette and runs the selected result (the first one when none is selected).</summary>
    public async Task RunSelectedAsync()
    {
        var index = SelectedIndex >= 0 ? SelectedIndex : 0;
        if (index >= Results.Count)
        {
            return;
        }

        var command = Results[index].Command;
        Close(cancelled: false);

        // Remembering the command is best effort: a failing settings store must not stop it from running.
        if (command.Group == PaletteGroup.Command)
        {
            try
            {
                await remember(command.Id);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Trace.TraceWarning("Could not remember a palette command: {0}", ex.GetType().Name);
            }
        }

        try
        {
            command.Run();
        }
        catch (Exception ex)
        {
            // Called from async void handlers, where an escaping exception would end the app.
            System.Diagnostics.Trace.TraceWarning("A palette command failed: {0}", ex.GetType().Name);
        }
    }

    /// <summary>Runs one result chosen with the pointer. Does nothing when the list changed and the row is gone.</summary>
    public Task RunAsync(PaletteRow row)
    {
        var index = Results.IndexOf(row);
        if (index < 0)
        {
            return Task.CompletedTask;
        }

        SelectedIndex = index;
        return RunSelectedAsync();
    }

    private async Task RefreshAsync()
    {
        _searching?.Cancel();
        var previous = _searching;
        var source = _searching = new CancellationTokenSource();
        previous?.Dispose();
        IReadOnlyList<PaletteCommand> found;
        try
        {
            found = await find(Query, source.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // Say so rather than keep showing results for an older query.
            System.Diagnostics.Trace.TraceWarning("The palette could not look up results: {0}", ex.GetType().Name);
            if (!source.IsCancellationRequested && IsOpen)
            {
                Results.Clear();
                SelectedIndex = -1;
                Hint = "Something went wrong while searching. Try typing again.";
            }

            return;
        }

        if (source.IsCancellationRequested || !IsOpen)
        {
            return;
        }

        Results.Clear();
        PaletteGroup? last = null;
        foreach (var command in found)
        {
            Results.Add(new PaletteRow(command, command.Group == last ? null : LabelOf(command.Group)));
            last = command.Group;
        }

        SelectedIndex = Results.Count > 0 ? 0 : -1;
        Hint = Results.Count > 0 ? string.Empty
            : string.IsNullOrWhiteSpace(Query) ? "Type to find a view, a date, a filter, a source or an item."
            : "Nothing found.";
    }

    private static string LabelOf(PaletteGroup group) => group switch
    {
        PaletteGroup.Command => "Commands",
        PaletteGroup.Date => "Dates",
        PaletteGroup.SavedFilter => "Saved filters",
        PaletteGroup.Source => "Sources",
        _ => "Items",
    };
}

using AllMyTasks.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AllMyTasks.Views;

public sealed partial class SourceEditorWindow : Window
{
    private const double _minimumMaxHeight = 320;

    public SourceEditorWindow()
    {
        InitializeComponent();
        Opened += (_, _) => FitToScreen();
        SizeChanged += (_, _) => ClampToScreen();
    }

    // The window sizes to its content; cap it at the screen's working area so the form
    // scrolls and the Cancel/Save buttons stay reachable.
    private void FitToScreen()
    {
        var screen = Screens.ScreenFromWindow(Owner ?? this) ?? Screens.Primary;
        if (screen is null)
        {
            return;
        }

        MaxHeight = Math.Max(_minimumMaxHeight, screen.WorkingArea.Height / screen.Scaling * 0.9);
        ClampToScreen();
    }

    // Switching to a taller provider grows the window downward from its initial Position.Y;
    // pull it back inside the working area so Cancel/Save stay visible.
    private void ClampToScreen()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null)
        {
            return;
        }

        var outerHeight = (int)Math.Ceiling((FrameSize?.Height ?? Bounds.Height) * screen.Scaling);
        if (outerHeight <= 0)
        {
            return;
        }

        var area = screen.WorkingArea;
        var maxY = Math.Max(area.Y, area.Bottom - outerHeight);
        var clampedY = Math.Clamp(Position.Y, area.Y, maxY);
        if (clampedY != Position.Y)
        {
            Position = new PixelPoint(Position.X, clampedY);
        }
    }

    private async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (DataContext is SourceEditorViewModel editor && await editor.SaveAsync())
        {
            Close(true);
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}

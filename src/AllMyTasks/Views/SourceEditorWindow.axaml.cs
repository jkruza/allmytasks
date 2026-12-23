using System;
using AllMyTasks.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace AllMyTasks.Views;

public sealed partial class SourceEditorWindow : Window
{
    public SourceEditorWindow()
    {
        InitializeComponent();
        Opened += (_, _) => FitToScreen();
    }

    // The window sizes to its content; cap it at the screen's working area so the form
    // scrolls and the Cancel/Save buttons stay reachable.
    private void FitToScreen()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null)
        {
            return;
        }

        MaxHeight = Math.Max(MinHeight, screen.WorkingArea.Height / screen.Scaling * 0.9);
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

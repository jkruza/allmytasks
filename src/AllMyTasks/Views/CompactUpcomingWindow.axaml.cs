using Avalonia.Controls;

namespace AllMyTasks.Views;

/// <summary>The small "coming up" window. <see cref="Services.CompactWindowService"/> owns its lifetime and placement.</summary>
public sealed partial class CompactUpcomingWindow : Window
{
    public CompactUpcomingWindow() => InitializeComponent();
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace CanvasDesktop.Overlays;

/// <summary>Read-only status card: a colour-coded dot, the task title and its roadmap context.</summary>
internal sealed class FocusedTaskPanel : Border
{
    private static SolidColorBrush Brush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private readonly Ellipse _dot = new() { Width = 7, Height = 7, Margin = new Thickness(0, 5, 8, 0), VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _title = new()
    {
        FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brush("#F1F5F9"),
        TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 40
    };
    private readonly TextBlock _context = new()
    {
        FontSize = 11.5, Foreground = Brush("#94A3B8"), TextWrapping = TextWrapping.Wrap,
        TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0), MaxHeight = 32
    };

    public FocusedTaskPanel()
    {
        Background = Brush("#E6111823");
        BorderBrush = Brush("#3A94A3B8");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(10);
        Padding = new Thickness(10, 8, 12, 8);
        MaxWidth = 320;
        HorizontalAlignment = HorizontalAlignment.Left;

        var text = new StackPanel { Orientation = Orientation.Vertical };
        text.Children.Add(_title);
        text.Children.Add(_context);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_dot);
        row.Children.Add(text);
        Child = row;
    }

    public void Update(FocusedTaskState state)
    {
        _title.Text = state.Title;
        _context.Text = state.Context ?? string.Empty;
        _context.Visibility = string.IsNullOrWhiteSpace(state.Context) ? Visibility.Collapsed : Visibility.Visible;
        _dot.Fill = Brush(state.Status switch
        {
            FocusedTaskStatus.Ready when state.IsStale => "#FBBF24",
            FocusedTaskStatus.Ready => "#34D399",
            FocusedTaskStatus.Empty => "#94A3B8",
            FocusedTaskStatus.Loading => "#FBBF24",
            FocusedTaskStatus.Expired or FocusedTaskStatus.Error => "#F87171",
            _ => "#64748B"
        });
        ToolTip = state.Tooltip ?? (string.IsNullOrWhiteSpace(state.Context) ? state.Title : $"{state.Title} · {state.Context}");
    }
}

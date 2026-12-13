using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Wpf.Ui.Controls;
using TextBlock = System.Windows.Controls.TextBlock;

namespace CanvasDesktop.Overlays;

/// <summary>Cache a real WPF-UI Badge as passive canvas artwork between telemetry updates.</summary>
internal sealed class TelemetryStatusPill
{
    internal Badge Badge { get; }
    internal string Label { get; }
    internal VisualBrush Brush { get; }
    private static Style? _badgeStyle;
    private static bool _styleLoaded;
    private static readonly object _styleGate = new();

    private static Style? GetBadgeStyle()
    {
        lock (_styleGate)
        {
            if (_styleLoaded) return _badgeStyle;
            _styleLoaded = true;
            try
            {
                var dict = (ResourceDictionary)Application.LoadComponent(
                    new Uri("/Wpf.Ui;component/Controls/Badge/Badge.xaml", UriKind.Relative));
                if (dict.Contains(typeof(Badge)))
                    _badgeStyle = dict[typeof(Badge)] as Style;
            }
            catch
            {
                _badgeStyle = null;
            }
            return _badgeStyle;
        }
    }

    public TelemetryStatusPill(AgentStatusReport report, double width, string? stateLabel = null, double scale = 1)
    {
        scale = double.IsFinite(scale) ? Math.Clamp(scale, 0.5, 3.0) : 1.0;
        Label = "● " + (stateLabel ?? report.State.ToString().ToUpperInvariant())
            + (string.IsNullOrWhiteSpace(report.Detail) ? "" : " · " + report.Detail.Replace('\r', ' ').Replace('\n', ' '));
        var color = ColorFor(report.State);
        var badgeStyle = GetBadgeStyle();
        double height = 28 * scale;
        Badge = new Badge
        {
            Style = badgeStyle, Appearance = ControlAppearance.Primary,
            Foreground = new SolidColorBrush(color), Background = new SolidColorBrush(Color.FromRgb(19, 29, 43)),
            BorderBrush = new SolidColorBrush(color), Padding = new Thickness(9 * scale, 4 * scale, 9 * scale, 4 * scale),
            Width = width, Height = height, IsHitTestVisible = false,
            Content = new TextBlock { Text = Label, FontSize = 12 * scale, FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Segoe UI"), TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap, MaxWidth = Math.Max(1, width - 20 * scale) }
        };
        AutomationProperties.SetName(Badge, Label);
        Badge.ApplyTemplate();
        Badge.Measure(new Size(width, height));
        Badge.Arrange(new Rect(0, 0, width, height));
        Badge.UpdateLayout();
        // WPF requires brushes that reference a visual to stay unfrozen.
        Brush = new VisualBrush(Badge) { Stretch = Stretch.None };
    }

    public static Color ColorFor(AgentExecutionState state) => state switch
    {
        AgentExecutionState.Working => Color.FromRgb(56, 189, 248),
        AgentExecutionState.Testing => Color.FromRgb(245, 158, 11),
        AgentExecutionState.Blocked => Color.FromRgb(251, 146, 60),
        AgentExecutionState.Done => Color.FromRgb(16, 185, 129),
        AgentExecutionState.Error => Color.FromRgb(239, 68, 68),
        AgentExecutionState.Live => Color.FromRgb(148, 163, 184),
        _ => Color.FromRgb(148, 163, 184)
    };
}

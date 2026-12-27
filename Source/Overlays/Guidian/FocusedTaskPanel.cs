using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System;
using CanvasDesktop.Ai.Guidian;

namespace CanvasDesktop.Overlays;

/// <summary>Read-only status card: a colour-coded dot, the task title and its roadmap context.</summary>
internal sealed class FocusedTaskPanel : Border
{
    private static SolidColorBrush Brush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private static readonly Style ToggleButtonStyle = (Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Setter Property="Background" Value="Transparent"/>
          <Setter Property="Foreground" Value="#F1F5F9"/>
          <Setter Property="BorderBrush" Value="Transparent"/>
          <Setter Property="BorderThickness" Value="0"/>
          <Setter Property="Padding" Value="0"/>
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="HorizontalContentAlignment" Value="Left"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="Button">
                <Border x:Name="Chrome" Background="{TemplateBinding Background}"
                        BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}"
                        CornerRadius="7" Padding="{TemplateBinding Padding}">
                  <ContentPresenter HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}"
                                    VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsMouseOver" Value="True">
                    <Setter TargetName="Chrome" Property="Background" Value="#2E4259"/>
                  </Trigger>
                  <Trigger Property="IsPressed" Value="True">
                    <Setter TargetName="Chrome" Property="Background" Value="#3B5570"/>
                  </Trigger>
                  <Trigger Property="IsKeyboardFocused" Value="True">
                    <Setter TargetName="Chrome" Property="BorderBrush" Value="#93C5FD"/>
                    <Setter TargetName="Chrome" Property="BorderThickness" Value="1"/>
                  </Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """);

    private static readonly Style OpenButtonStyle = (Style)XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
          <Setter Property="Background" Value="#24324A"/>
          <Setter Property="Foreground" Value="#F1F5F9"/>
          <Setter Property="BorderBrush" Value="#475569"/>
          <Setter Property="BorderThickness" Value="1"/>
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="Button">
                <Border x:Name="Chrome" Background="{TemplateBinding Background}"
                        BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}"
                        CornerRadius="6" Padding="{TemplateBinding Padding}">
                  <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="True"/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsMouseOver" Value="True">
                    <Setter TargetName="Chrome" Property="Background" Value="#334863"/>
                  </Trigger>
                  <Trigger Property="IsPressed" Value="True">
                    <Setter TargetName="Chrome" Property="Background" Value="#1B283C"/>
                  </Trigger>
                  <Trigger Property="IsKeyboardFocused" Value="True">
                    <Setter TargetName="Chrome" Property="BorderBrush" Value="#93C5FD"/>
                  </Trigger>
                  <Trigger Property="IsEnabled" Value="False">
                    <Setter TargetName="Chrome" Property="Opacity" Value="0.45"/>
                  </Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """);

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
    private readonly StackPanel _details = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _detailText = new() { Foreground = Brush("#CBD5E1"), TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly TextBlock _updated = new() { Foreground = Brush("#94A3B8"), TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _open = new() { Content = "Open in Guidian", Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(10, 5, 10, 5), HorizontalAlignment = HorizontalAlignment.Left, Style = OpenButtonStyle };
    public event Action? OpenGuidian;

    public void SetNavigationLabel(string label)
    {
        if (!string.Equals(_open.Content as string, label, StringComparison.Ordinal)) _open.Content = label;
    }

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
        row.Children.Add(new TextBlock { Text = " ▾", Foreground = Brush("#94A3B8"), VerticalAlignment = VerticalAlignment.Top });
        var toggle = new Button { Content = row, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Left, Cursor = System.Windows.Input.Cursors.Hand,
            Style = ToggleButtonStyle };
        System.Windows.Automation.AutomationProperties.SetName(toggle, "Show or hide Guidian focus details");
        toggle.Click += (_, _) => _details.Visibility = _details.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        _open.Click += (_, _) => OpenGuidian?.Invoke();
        _details.Children.Add(new ScrollViewer { Content = _detailText, MaxHeight = 220,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        _details.Children.Add(_updated);
        _details.Children.Add(_open);
        var root = new StackPanel();
        root.Children.Add(toggle);
        root.Children.Add(_details);
        Child = root;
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

    public void UpdateDetails(GuidianSnapshot snapshot)
    {
        var focus = snapshot.Focus;
        string progress = focus?.TotalSubtasks is > 0 && focus.CompletedSubtasks is { } done
            ? $"\nProgress: {done} of {focus.TotalSubtasks} subtasks complete" : "";
        _detailText.Text = focus == null ? "No focused task available."
            : $"Task: {focus.Title}\nMilestone: {focus.MilestoneTitle}\nRoadmap: {focus.RoadmapTitle}{progress}";
        string updated = snapshot.RefreshedAt is { } time ? $"Last updated: {time.ToLocalTime():g}" : "Not refreshed yet";
        _updated.Text = snapshot.IsStale || snapshot.State == GuidianConnectionState.Error
            ? updated + " · Last known information; refresh failed." : updated;
    }
}

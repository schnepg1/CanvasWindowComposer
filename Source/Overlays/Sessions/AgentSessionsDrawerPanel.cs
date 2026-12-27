using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Presentation-only side drawer for agents: a permanent rail, project groups and one
/// camera-flight action per row. Agent cards are listed whether or not a terminal session
/// runs for them; the panel owns no processes or canvas state.
/// </summary>
internal sealed class AgentSessionsDrawerPanel : UserControl
{
    internal const double RailWidth = 36, PanelWidth = 396, FullWidth = RailWidth + PanelWidth;
    internal const double FoldedHeight = 226;

    private readonly TextBlock _count = new(), _railCount = new(), _status = new(), _empty = new();
    private readonly TextBlock _chevron = new() { FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Button _rail;
    private readonly Button _backpackTile;
    private readonly TextBox _filter;
    private readonly StackPanel _rows = new();
    private readonly ScrollViewer _scroll;
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(FrameworkElement View, AgentSessionEntry Entry)> _visible = [];
    private AgentSessionDirectory _directory = AgentSessionDirectory.Empty;
    private string? _signature;
    private bool _reduceMotion;
    private bool? _expanded;
    private int _focusIndex = -1;

    private static readonly Color FallbackAccent = Color.FromRgb(148, 163, 184);
    private static readonly Dictionary<string, SolidColorBrush> Inks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The user folded or unfolded the drawer.</summary>
    public event Action? ToggleRequested;
    /// <summary>The refresh button was pressed.</summary>
    public event Action? RefreshRequested;
    /// <summary>The fly button of a linked row was pressed.</summary>
    public event Action<Guid>? FlyRequested;
    public event Action<Guid>? RenameRequested;
    /// <summary>The backpack symbol tile below the rail was pressed.</summary>
    public event Action? BackpackRequested;

    /// <summary>Hover and rebuild allocate no brushes: the parsed inks are frozen and reused.</summary>
    private static SolidColorBrush Ink(string color)
    {
        if (Inks.TryGetValue(color, out var cached)) return cached;
        var created = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
        created.Freeze();
        Inks[color] = created;
        return created;
    }

    public AgentSessionsDrawerPanel()
    {
        Width = FullWidth;
        HorizontalAlignment = HorizontalAlignment.Left;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Foreground = Ink("#E7EFF6");
        Focusable = true;
        PreviewKeyDown += OnPanelKeyDown;

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(RailWidth) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        Content = root;

        var railBody = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        railBody.Children.Add(_chevron);
        railBody.Children.Add(new TextBlock
        {
            Text = "AGENTS",
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            LayoutTransform = new RotateTransform(-90),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 10)
        });
        _railCount.FontSize = 11;
        _railCount.HorizontalAlignment = HorizontalAlignment.Center;
        railBody.Children.Add(_railCount);

        _rail = new Button
        {
            Content = railBody,
            Background = Ink("#203B4C"),
            Foreground = Ink("#A5EBE0"),
            BorderBrush = Ink("#466577"),
            BorderThickness = new Thickness(1, 1, 0, 1),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            Height = 176,
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = "Open agent sessions"
        };
        AutomationProperties.SetName(_rail, "Toggle agent sessions drawer");
        _rail.Click += (_, _) => ToggleRequested?.Invoke();
        var railColumn = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        railColumn.Children.Add(_rail);
        _backpackTile = new Button
        {
            Content = BackpackPanel.BagGlyph(20),
            Background = Ink("#2C2518"),
            Foreground = Ink("#EAC487"),
            BorderBrush = Ink("#7C6339"),
            BorderThickness = new Thickness(1, 0, 0, 1),
            Padding = new Thickness(0),
            Cursor = Cursors.Hand,
            Height = 42,
            Margin = new Thickness(0, 4, 0, 0),
            ToolTip = "Open backpack · I"
        };
        AutomationProperties.SetName(_backpackTile, "Open backpack");
        _backpackTile.Click += (_, _) => BackpackRequested?.Invoke();
        railColumn.Children.Add(_backpackTile);
        root.Children.Add(railColumn);

        SetExpanded(false);

        var shell = new Border
        {
            Background = new LinearGradientBrush(Color.FromRgb(23, 38, 52), Color.FromRgb(12, 22, 34), 90),
            BorderBrush = Ink("#466577"),
            BorderThickness = new Thickness(0, 1, 1, 1),
            CornerRadius = new CornerRadius(0, 14, 14, 0),
            Padding = new Thickness(18)
        };
        Grid.SetColumn(shell, 1);
        root.Children.Add(shell);

        var layout = new Grid();
        shell.Child = layout;
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        layout.Children.Add(header);
        header.Children.Add(new TextBlock
        {
            Text = "AGENT RUNTIME",
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = Ink("#80DBCD")
        });
        header.Children.Add(new TextBlock
        {
            Text = "Agents",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 3)
        });
        _count.FontSize = 11;
        _count.Foreground = Ink("#94ABBF");
        header.Children.Add(_count);

        var search = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        _filter = new TextBox
        {
            Background = Ink("#12222F"),
            Foreground = Ink("#E7EFF6"),
            CaretBrush = Ink("#7DD3FC"),
            BorderBrush = Ink("#345367"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 5, 8, 5),
            FontSize = 12,
            ToolTip = "Filter by project, agent, title, role or terminal ID"
        };
        AutomationProperties.SetName(_filter, "Filter agent sessions");
        var hint = new TextBlock
        {
            Text = "Filter agents\u2026",
            FontSize = 12,
            Foreground = Ink("#7E93A6"),
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        _filter.TextChanged += (_, _) =>
        {
            hint.Visibility = string.IsNullOrEmpty(_filter.Text) ? Visibility.Visible : Visibility.Collapsed;
            Rebuild(resetScroll: true);
        };
        search.Children.Add(_filter);
        search.Children.Add(hint);
        header.Children.Add(search);

        var list = new Grid();
        Grid.SetRow(list, 1);
        layout.Children.Add(list);
        _scroll = new ScrollViewer
        {
            Content = _rows,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 5, 0)
        };
        list.Children.Add(_scroll);
        _empty.TextWrapping = TextWrapping.Wrap;
        _empty.TextAlignment = TextAlignment.Center;
        _empty.Foreground = Ink("#94ABBF");
        _empty.FontSize = 12.5;
        _empty.LineHeight = 22;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.Visibility = Visibility.Collapsed;
        list.Children.Add(_empty);

        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        Grid.SetRow(footer, 2);
        layout.Children.Add(footer);
        _status.TextWrapping = TextWrapping.Wrap;
        _status.FontSize = 11;
        _status.LineHeight = 16;
        _status.Foreground = Ink("#AEC2D1");
        footer.Children.Add(_status);
        var refresh = new Button
        {
            Content = "Refresh agents",
            Margin = new Thickness(0, 10, 0, 0),
            Padding = new Thickness(10, 6, 10, 6),
            Background = Ink("#233D50"),
            Foreground = Ink("#A5EBE0"),
            BorderBrush = Ink("#426275"),
            Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Left
        };
        AutomationProperties.SetName(refresh, "Refresh agent sessions");
        refresh.Click += (_, _) => RefreshRequested?.Invoke();
        footer.Children.Add(refresh);

        Update(AgentSessionDirectory.Empty, null, reduceMotion: false);
    }

    public void SetExpanded(bool expanded)
    {
        if (_expanded == expanded) return;
        _expanded = expanded;
        _chevron.Text = expanded ? "\u2039" : "\u203a";
        _rail.ToolTip = expanded ? "Fold agent sessions" : "Open agent sessions";
    }

    public void Update(AgentSessionDirectory directory, string? status, bool reduceMotion)
    {
        SetStatus(status);
        UpdateDirectory(directory, reduceMotion);
    }

    internal void UpdateDirectory(AgentSessionDirectory directory, bool reduceMotion)
    {
        _directory = directory;
        _reduceMotion = reduceMotion;
        string agents = directory.TotalCount == 1 ? "1 agent" : $"{directory.TotalCount} agents";
        string live = directory.SessionCount == 1 ? "1 live" : $"{directory.SessionCount} live";
        _count.Text = $"{agents} \u00b7 {live} \u00b7 " +
            (directory.ProjectCount == 1 ? "1 project" : $"{directory.ProjectCount} projects");
        _railCount.Text = directory.TotalCount.ToString();
        var signature = Signature(directory);
        if (signature == _signature) return;
        _signature = signature;
        Rebuild();
    }

    public void SetStatus(string? status) => _status.Text = status ?? "";

    /// <summary>Clears the filter and reports whether anything was filtered.</summary>
    internal bool ClearFilter()
    {
        if (string.IsNullOrEmpty(_filter.Text)) return false;
        _filter.Text = "";
        return true;
    }

    internal void SetFilter(string text) => _filter.Text = text;

    internal int VisibleRowCount => _visible.Count;

    internal int FocusedRowIndex => _focusIndex;

    /// <summary>Moves the keyboard cursor through the visible rows and reports whether it moved.</summary>
    internal bool MoveFocus(int delta)
    {
        if (_visible.Count == 0) return false;
        int next = _focusIndex < 0
            ? (delta >= 0 ? 0 : _visible.Count - 1)
            : Math.Clamp(_focusIndex + delta, 0, _visible.Count - 1);
        if (next == _focusIndex) return false;
        _focusIndex = next;
        _visible[next].View.Focus();
        _visible[next].View.BringIntoView();
        return true;
    }

    /// <summary>Flies to the focused row when it has a canvas card. Returns whether a flight was requested.</summary>
    internal bool ActivateFocusedRow()
    {
        if (_visible.Count == 0) return false;
        // Enter from the filter acts on the first match before the cursor has been moved.
        int index = _focusIndex < 0 ? 0 : _focusIndex;
        if (index >= _visible.Count) return false;
        var entry = _visible[index].Entry;
        if (!entry.CanFly || entry.CardId is not { } cardId) return false;
        FlyRequested?.Invoke(cardId);
        return true;
    }

    private void OnPanelKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && MoveFocus(1)) { e.Handled = true; return; }
        if (e.Key == Key.Up && MoveFocus(-1)) { e.Handled = true; return; }
        if (e.Key == Key.Enter && e.Source is not Button && ActivateFocusedRow()) e.Handled = true;
    }

    private static string RowKey(AgentSessionEntry entry)
        => entry.Address.Length > 0 ? entry.Address : "card:" + entry.CardId;

    private static string Signature(AgentSessionDirectory directory) => string.Join('\u001f',
        directory.Projects.SelectMany(project => project.Sessions.Select(session => string.Join('|',
            RowKey(session), session.Title, session.AgentLabel, session.Link, session.AgentState,
            session.ProjectFolder, session.RoleText, session.CardId))));

    private void Rebuild(bool resetScroll = false)
    {
        double offset = resetScroll ? 0 : _scroll.VerticalOffset;
        _rows.Children.Clear();
        _visible.Clear();
        _focusIndex = -1;

        var tokens = _filter.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var projects = _directory.Projects
            .Select(project => (Project: project,
                Sessions: project.Sessions.Where(entry => Matches(entry, tokens)).ToArray()))
            .Where(group => group.Sessions.Length > 0)
            .ToArray();
        var live = _directory.Projects.SelectMany(project => project.Sessions)
            .Select(RowKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _seen.IntersectWith(live);
        _empty.Visibility = projects.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text = tokens.Length == 0
            ? "No agents found.\n\nAgent cards and their terminal sessions appear here, grouped by project."
            : $"No agent matches \u201c{_filter.Text.Trim()}\u201d.";

        int stagger = 0;
        foreach (var (project, sessions) in projects)
        {
            _rows.Children.Add(BuildProjectHeader(project, sessions.Length));
            foreach (var entry in sessions)
            {
                string key = RowKey(entry);
                bool added = !_seen.Contains(key);
                var row = BuildRow(entry, _visible.Count);
                _rows.Children.Add(row);
                _visible.Add((row, entry));
                if (added && !_reduceMotion && tokens.Length == 0)
                {
                    var delay = TimeSpan.FromMilliseconds(Math.Min(stagger++, 6) * 45);
                    var move = new TranslateTransform();
                    row.RenderTransform = move;
                    var duration = TimeSpan.FromMilliseconds(320);
                    move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(26, 0, duration)
                    { BeginTime = delay, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                    row.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { BeginTime = delay });
                }
            }
        }
        _seen.UnionWith(live);
        _scroll.ScrollToVerticalOffset(offset);
    }

    private static bool Matches(AgentSessionEntry entry, string[] tokens)
    {
        foreach (var token in tokens)
        {
            if (entry.Title.Contains(token, StringComparison.OrdinalIgnoreCase)
                || entry.AgentLabel.Contains(token, StringComparison.OrdinalIgnoreCase)
                || entry.ProjectName.Contains(token, StringComparison.OrdinalIgnoreCase)
                || entry.ProjectFolder.Contains(token, StringComparison.OrdinalIgnoreCase)
                || entry.Address.Contains(token, StringComparison.OrdinalIgnoreCase)
                || entry.LinkLabel.Contains(token, StringComparison.OrdinalIgnoreCase)
                || entry.RoleText.Contains(token, StringComparison.OrdinalIgnoreCase))
                continue;
            return false;
        }
        return true;
    }

    private static FrameworkElement BuildProjectHeader(AgentSessionProject project, int count)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 5) };
        var title = new Grid();
        title.ColumnDefinitions.Add(new ColumnDefinition());
        title.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBlock
        {
            Text = project.Name,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Ink("#7DD3FC"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        title.Children.Add(name);
        var badge = new TextBlock
        {
            Text = count.ToString(),
            FontSize = 10.5,
            Foreground = Ink("#94A3B8"),
            Margin = new Thickness(8, 0, 0, 0)
        };
        Grid.SetColumn(badge, 1);
        title.Children.Add(badge);
        panel.Children.Add(title);

        var folder = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(project.Folder) ? "No folder reported" : project.Folder,
            FontSize = 9.5,
            Foreground = Ink("#8299AB"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = project.Folder
        };
        panel.Children.Add(folder);
        return panel;
    }

    private FrameworkElement BuildRow(AgentSessionEntry entry, int index)
    {
        var background = entry.Link == AgentSessionLinkState.Orphaned ? "#33281A" : "#1D3042";
        var border = entry.Link == AgentSessionLinkState.Orphaned ? "#7C5B2A" : "#344F63";
        var hoverBackground = entry.Link == AgentSessionLinkState.Orphaned ? "#3E3121" : "#24405A";
        var hoverBorder = entry.Link == AgentSessionLinkState.Orphaned ? "#9A7335" : "#4C7A9E";
        var row = new Border
        {
            Background = Ink(background),
            BorderBrush = Ink(border),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 9, 10, 9),
            Margin = new Thickness(0, 0, 0, 6),
            ToolTip = RowTooltip(entry),
            Focusable = true
        };
        AutomationProperties.SetName(row, entry.Title);

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition());
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Child = content;

        var accent = Accent(entry.AgentAccent);
        var avatar = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromArgb(52, accent.R, accent.G, accent.B)),
            BorderBrush = new SolidColorBrush(accent),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = Initial(entry.AgentLabel),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        content.Children.Add(avatar);

        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(body, 1);
        content.Children.Add(body);
        body.Children.Add(new TextBlock
        {
            Text = entry.Title,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = Ink("#EDF5FC")
        });

        var meta = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
        meta.Children.Add(new Border
        {
            Width = 7,
            Height = 7,
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(StateColor(entry.AgentState)),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        });
        meta.Children.Add(new TextBlock
        {
            Text = entry.HasSession
                ? $"{entry.AgentLabel} \u00b7 {StateLabel(entry.AgentState)} \u00b7 {entry.Address}"
                : $"{entry.AgentLabel} \u00b7 no live session",
            FontSize = 10,
            Foreground = Ink("#A7BFD0"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        body.Children.Add(meta);

        if (entry.Link != AgentSessionLinkState.Linked)
        {
            body.Children.Add(new TextBlock
            {
                Text = entry.LinkLabel,
                FontSize = 9.5,
                Foreground = Ink(entry.Link == AgentSessionLinkState.Orphaned ? "#F2C879" : "#8299AB"),
                Margin = new Thickness(0, 2, 0, 0)
            });
        }

        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        if (entry.CardId is { } cardId && entry.Link is not AgentSessionLinkState.Orphaned and not AgentSessionLinkState.External)
        {
            var rename = new Button
            {
                Content = "Rename",
                FontSize = 10.5,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(7, 3, 8, 3),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand,
                Background = Ink("#1E293B"),
                BorderBrush = Ink("#4C7A9E"),
                BorderThickness = new Thickness(1),
                Foreground = Ink("#DBEAFE")
            };
            AutomationProperties.SetName(rename, "Rename agent " + entry.Title);
            rename.Click += (_, _) => RenameRequested?.Invoke(cardId);
            actions.Children.Add(rename);
        }
        actions.Children.Add(BuildFlyButton(entry));
        Grid.SetColumn(actions, 2);
        content.Children.Add(actions);

        row.MouseEnter += (_, _) =>
        {
            row.Background = Ink(hoverBackground);
            row.BorderBrush = Ink(hoverBorder);
        };
        row.MouseLeave += (_, _) =>
        {
            if (row.IsKeyboardFocusWithin) return;
            row.Background = Ink(background);
            row.BorderBrush = Ink(border);
        };
        row.GotKeyboardFocus += (_, _) =>
        {
            _focusIndex = index;
            row.Background = Ink(hoverBackground);
            row.BorderBrush = Ink("#7DD3FC");
            row.BorderThickness = new Thickness(2);
        };
        row.LostKeyboardFocus += (_, _) =>
        {
            row.Background = Ink(background);
            row.BorderBrush = Ink(border);
            row.BorderThickness = new Thickness(1);
        };
        return row;
    }

    private Button BuildFlyButton(AgentSessionEntry entry)
    {
        var glyph = new TextBlock
        {
            Text = "\u2708",
            FontSize = 11,
            Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var label = new TextBlock { Text = "Fly", FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
        var stack = new StackPanel { Orientation = Orientation.Horizontal };
        stack.Children.Add(glyph);
        stack.Children.Add(label);

        var button = new Button
        {
            Content = stack,
            IsEnabled = entry.CanFly,
            Padding = new Thickness(7, 3, 8, 3),
            Margin = new Thickness(8, 0, 0, 0),
            MinWidth = 56,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = entry.CanFly ? Cursors.Hand : Cursors.Arrow,
            ToolTip = entry.LinkHint,
            Background = Ink(entry.CanFly ? "#1E3A8A" : "#1E293B"),
            BorderBrush = Ink(entry.CanFly ? "#3B82F6" : "#334155"),
            BorderThickness = new Thickness(1),
            Foreground = Ink(entry.CanFly ? "#DBEAFE" : "#64748B")
        };
        AutomationProperties.SetName(button, "Fly to agent card " + entry.Title);
        if (entry.CanFly && entry.CardId is { } cardId)
            button.Click += (_, _) => FlyRequested?.Invoke(cardId);
        return button;
    }

    private static string RowTooltip(AgentSessionEntry entry)
    {
        string folder = string.IsNullOrWhiteSpace(entry.ProjectFolder) ? "No project folder reported" : entry.ProjectFolder;
        string role = entry.RoleText.Length == 0 ? ""
            : (entry.RoleText.Length <= 240 ? entry.RoleText : entry.RoleText[..240] + "\u2026") + "\n";
        string session = entry.HasSession ? $"Session {entry.SessionName} ({entry.Address})" : "No live session";
        return $"{folder}\n{role}{session}\n{entry.LinkHint}";
    }

    private static string StateLabel(string? state) => string.IsNullOrEmpty(state) ? "no status" : state;

    private static Color StateColor(string? state) => state?.ToLowerInvariant() switch
    {
        "idle" => Color.FromRgb(52, 211, 153),
        "working" => Color.FromRgb(96, 165, 250),
        "done" => Color.FromRgb(167, 139, 250),
        "blocked" => Color.FromRgb(245, 158, 11),
        "error" => Color.FromRgb(239, 68, 68),
        _ => Color.FromRgb(148, 163, 184)
    };

    private static Color Accent(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return FallbackAccent;
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or InvalidCastException)
        { return FallbackAccent; }
    }

    private static string Initial(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return "A";
        var parts = label.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? string.Concat(parts[0][0], parts[1][0]) : label[..1].ToUpperInvariant();
    }
}

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

internal sealed class AgentSkillsPickerWindow : CanvasPanelWindow, IDisposable
{
    private static readonly Brush SurfaceBg = Freeze(Color.FromRgb(17, 21, 30));
    private static readonly Brush CardBg = Freeze(Color.FromRgb(25, 28, 39));
    private static readonly Brush CardHoverBg = Freeze(Color.FromRgb(34, 39, 54));
    private static readonly Brush BorderBrushColor = Freeze(Color.FromRgb(51, 65, 85));
    private static readonly Brush AccentBrush = Freeze(Color.FromRgb(6, 182, 212));
    private static readonly Brush TextPrimary = Freeze(Color.FromRgb(225, 231, 243));
    private static readonly Brush TextMuted = Freeze(Color.FromRgb(147, 152, 167));
    private static readonly Brush WarningBrush = Freeze(Color.FromRgb(245, 158, 11));

    private readonly SkillLibraryService _library;
    private readonly TextBox _searchBox;
    private readonly StackPanel _listPanel;
    private readonly TextBlock _summaryText;
    private readonly TextBlock _statusText;
    private readonly Button _importButton;
    private readonly CheckBox _ignoreProjectBox;
    private readonly CheckBox _ignoreTeamBox;

    private Guid _cardId;
    private List<string> _selectedIds = [];
    private bool _ignoreProject;
    private bool _ignoreTeam;
    private bool _updatingUi;
    private bool _isImporting;
    private bool _disposing;

    public event Action<Guid, ImmutableArray<string>, bool, bool>? SelectionChanged;
    public event Action? CloseRequested;
    internal Func<Guid, ResolvedCardSkills?>? ResolveSkills { get; set; }

    public AgentSkillsPickerWindow(SkillLibraryService library)
    {
        _library = library ?? throw new ArgumentNullException(nameof(library));

        Title = "Agent Skills";
        Width = 340;
        Height = 420;

        var root = new Border
        {
            Background = SurfaceBg,
            BorderBrush = AccentBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12)
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header
        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        var closeBtn = new Button
        {
            Content = "✕",
            Width = 24,
            Height = 24,
            Background = Brushes.Transparent,
            Foreground = TextMuted,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            FontWeight = FontWeights.Bold
        };
        closeBtn.Click += (_, _) => CloseRequested?.Invoke();
        DockPanel.SetDock(closeBtn, Dock.Right);

        _importButton = new Button
        {
            Content = "Import External",
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 6, 0),
            Background = CardBg,
            Foreground = AccentBrush,
            BorderBrush = BorderBrushColor,
            BorderThickness = new Thickness(1),
            FontSize = 11,
            Cursor = Cursors.Hand
        };
        _importButton.Click += async (_, _) => await ImportExternalSkillsAsync();
        DockPanel.SetDock(_importButton, Dock.Right);

        var titleBlock = new TextBlock
        {
            Text = "Skills",
            Foreground = TextPrimary,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(closeBtn);
        header.Children.Add(_importButton);
        header.Children.Add(titleBlock);
        Grid.SetRow(header, 0);
        grid.Children.Add(header);

        // Search box
        _searchBox = new TextBox
        {
            Background = CardBg,
            Foreground = TextPrimary,
            CaretBrush = TextPrimary,
            BorderBrush = BorderBrushColor,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 5, 8, 5),
            FontSize = 12,
            Margin = new Thickness(0, 0, 0, 8)
        };
        _searchBox.TextChanged += (_, _) => RebuildList();
        Grid.SetRow(_searchBox, 1);
        grid.Children.Add(_searchBox);

        // Skill list
        _listPanel = new StackPanel { Orientation = Orientation.Vertical };
        var scroller = new ScrollViewer
        {
            Content = _listPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroller, 2);
        grid.Children.Add(scroller);

        // Opt-out checkboxes
        var optOutPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 8, 0, 4)
        };
        _ignoreProjectBox = new CheckBox
        {
            Content = "Ignore Project",
            Foreground = TextMuted,
            FontSize = 11,
            Margin = new Thickness(0, 0, 12, 0),
            Cursor = Cursors.Hand
        };
        _ignoreTeamBox = new CheckBox
        {
            Content = "Ignore Team",
            Foreground = TextMuted,
            FontSize = 11,
            Cursor = Cursors.Hand
        };
        _ignoreProjectBox.Checked += OnOptOutChanged;
        _ignoreProjectBox.Unchecked += OnOptOutChanged;
        _ignoreTeamBox.Checked += OnOptOutChanged;
        _ignoreTeamBox.Unchecked += OnOptOutChanged;
        optOutPanel.Children.Add(_ignoreProjectBox);
        optOutPanel.Children.Add(_ignoreTeamBox);
        Grid.SetRow(optOutPanel, 3);
        grid.Children.Add(optOutPanel);

        // Footer
        var footer = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 4, 0, 0) };
        _summaryText = new TextBlock
        {
            Foreground = TextMuted,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(_summaryText, Dock.Right);

        _statusText = new TextBlock
        {
            Foreground = TextMuted,
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        footer.Children.Add(_summaryText);
        footer.Children.Add(_statusText);
        Grid.SetRow(footer, 4);
        grid.Children.Add(footer);

        root.Child = grid;
        Content = root;

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseRequested?.Invoke();
            }
        };
        Deactivated += (_, _) =>
        {
            if (!_isImporting && IsVisible)
                CloseRequested?.Invoke();
        };

        _library.Changed += OnLibraryChanged;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = (HWND)new WindowInteropHelper(this).Handle;
        int style = PInvoke.GetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        PInvoke.SetWindowLong(handle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, style & ~0x08000000);
        HwndSource.FromHwnd((IntPtr)handle)?.AddHook(OnWindowMessage);
    }

    private static IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmMouseActivate = 0x0021;
        const int MaActivate = 1;
        if (message == WmMouseActivate)
        {
            handled = true;
            return (IntPtr)MaActivate;
        }
        return IntPtr.Zero;
    }

    public void Bind(Guid cardId, AgentPlugSlotState? slot)
    {
        _cardId = cardId;
        _selectedIds = slot?.SelectedSkillIds is { IsDefaultOrEmpty: false } ids
            ? ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        _ignoreProject = slot?.IgnoreProjectSkills == true;
        _ignoreTeam = slot?.IgnoreTeamSkills == true;

        _updatingUi = true;
        try
        {
            _ignoreProjectBox.IsChecked = _ignoreProject;
            _ignoreTeamBox.IsChecked = _ignoreTeam;
            _searchBox.Text = string.Empty;
        }
        finally
        {
            _updatingUi = false;
        }

        RebuildList();
    }

    public void PositionNear(Point screenAnchorPx, System.Drawing.Rectangle workingArea,
        double? dpiScaleX = null, double? dpiScaleY = null)
    {
        var transform = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice;
        double dpiX = dpiScaleX is > 0 ? dpiScaleX.Value : transform?.M11 ?? 1.0;
        double dpiY = dpiScaleY is > 0 ? dpiScaleY.Value : transform?.M22 ?? 1.0;

        double workLeft = workingArea.Left / dpiX;
        double workTop = workingArea.Top / dpiY;
        double workRight = workingArea.Right / dpiX;
        double workBottom = workingArea.Bottom / dpiY;

        double desiredLeft = screenAnchorPx.X / dpiX;
        double desiredTop = screenAnchorPx.Y / dpiY + 8;

        double maxLeft = Math.Max(workLeft, workRight - Width);
        double maxTop = Math.Max(workTop, workBottom - Height);

        Left = Math.Clamp(desiredLeft, workLeft, maxLeft);
        Top = Math.Clamp(desiredTop, workTop, maxTop);
    }

    public void RaiseWithoutActivation()
    {
        if (!IsVisible) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
            CanvasZOrder.PlaceAtCeiling(handle, ShouldClampBelowTaskbar);
    }

    internal async Task ImportExternalSkillsAsync()
    {
        if (_isImporting) return;
        _isImporting = true;
        _importButton.IsEnabled = false;
        _statusText.Text = "Importing external skills…";
        try
        {
            await _library.RefreshAsync(runImport: true);
            void ApplySuccess()
            {
                _isImporting = false;
                _importButton.IsEnabled = true;
                _statusText.Text = $"Library: {_library.Skills.Count} skills";
                RebuildList();
            }
            if (Dispatcher.CheckAccess()) ApplySuccess();
            else await Dispatcher.InvokeAsync(ApplySuccess);
        }
        catch (Exception ex)
        {
            void ApplyError()
            {
                _isImporting = false;
                _importButton.IsEnabled = true;
                _statusText.Text = $"Import failed: {ex.Message}";
            }
            if (Dispatcher.CheckAccess()) ApplyError();
            else await Dispatcher.InvokeAsync(ApplyError);
        }
    }

    public void Dispose()
    {
        _disposing = true;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_disposing)
        {
            e.Cancel = true;
            Hide();
            CloseRequested?.Invoke();
            return;
        }
        base.OnClosing(e);
    }

    private void OnLibraryChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke((Action)RebuildList);
            return;
        }
        RebuildList();
    }

    private void OnOptOutChanged(object sender, RoutedEventArgs e)
    {
        if (_updatingUi) return;
        _ignoreProject = _ignoreProjectBox.IsChecked == true;
        _ignoreTeam = _ignoreTeamBox.IsChecked == true;
        EmitSelectionChanged();
        RebuildList();
    }

    private void RebuildList()
    {
        _listPanel.Children.Clear();
        string query = _searchBox.Text.Trim();
        var skills = _library.Skills;
        var resolved = ResolveSkills?.Invoke(_cardId);
        var provenance = resolved?.ActiveSkills.ToDictionary(s => s.Manifest.Id, s => s.Provenance, StringComparer.OrdinalIgnoreCase)
            ?? _selectedIds.Where(id => _library.FindById(id) != null)
                .ToDictionary(id => id, _ => SkillProvenance.Agent, StringComparer.OrdinalIgnoreCase);
        var filtered = skills.Where(skill => MatchesQuery(skill, query))
            .OrderBy(skill => skill.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(skill => skill.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var active = filtered.Where(skill => provenance.ContainsKey(skill.Id)).ToList();
        var available = filtered.Where(skill => !provenance.ContainsKey(skill.Id)).ToList();

        AddSection("Active skills", active, skill => BuildSkillRow(skill, provenance[skill.Id]));

        var knownIds = new HashSet<string>(skills.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        var missing = _selectedIds.Where(id => !knownIds.Contains(id))
            .Where(id => string.IsNullOrEmpty(query) || id.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0)
        {
            AddHeading("Missing skills");
            foreach (string missingId in missing) _listPanel.Children.Add(BuildMissingRow(missingId));
        }
        AddSection("Available skills", available, skill => BuildSkillRow(skill, SkillProvenance.None));

        if (_listPanel.Children.Count == 0)
        {
            _listPanel.Children.Add(new TextBlock
            {
                Text = skills.Count == 0 ? "No skills in library. Click 'Import External' or drop a skill folder." : "No matching skills.",
                Foreground = TextMuted,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(4, 12, 4, 12)
            });
        }

        _summaryText.Text = _selectedIds.Count == 1 ? "1 selected" : $"{_selectedIds.Count} selected";
        if (string.IsNullOrEmpty(_statusText.Text) || _statusText.Text.StartsWith("Library:", StringComparison.Ordinal))
            _statusText.Text = $"Library: {skills.Count} skills";
    }

    private void AddSection(string title, List<SkillManifest> skills, Func<SkillManifest, UIElement> buildRow)
    {
        if (skills.Count == 0) return;
        AddHeading(title);
        foreach (var skill in skills) _listPanel.Children.Add(buildRow(skill));
    }

    private void AddHeading(string title) => _listPanel.Children.Add(new TextBlock
    {
        Text = title, Foreground = TextMuted, FontSize = 11, FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(2, 6, 2, 6)
    });

    private UIElement BuildSkillRow(SkillManifest skill, SkillProvenance provenance)
    {
        bool isSelected = _selectedIds.Contains(skill.Id, StringComparer.OrdinalIgnoreCase);
        var row = new Border
        {
            Background = CardBg,
            BorderBrush = isSelected ? AccentBrush : BorderBrushColor,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 6),
            Cursor = Cursors.Hand
        };

        var panel = new StackPanel { Orientation = Orientation.Vertical };
        var top = new DockPanel { LastChildFill = true };
        var box = new CheckBox
        {
            IsChecked = isSelected,
            ToolTip = "Select to attach this skill directly to the agent. Inherited skills remain active unless inheritance is ignored.",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        DockPanel.SetDock(box, Dock.Left);

        var originTag = new TextBlock
        {
            Text = skill.SourceCli ?? skill.Origin.ToString().ToLowerInvariant(),
            Foreground = TextMuted,
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0)
        };
        DockPanel.SetDock(originTag, Dock.Right);

        var nameText = new TextBlock
        {
            Text = skill.Name,
            Foreground = TextPrimary,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        top.Children.Add(box);
        top.Children.Add(originTag);
        top.Children.Add(nameText);
        panel.Children.Add(top);

        if (provenance != SkillProvenance.None)
        {
            var sources = new List<string>();
            if (provenance.HasFlag(SkillProvenance.Agent)) sources.Add("Agent");
            if (provenance.HasFlag(SkillProvenance.Team)) sources.Add("Team");
            if (provenance.HasFlag(SkillProvenance.Project)) sources.Add("Project");
            panel.Children.Add(new TextBlock { Text = "Active via " + string.Join(", ", sources), Foreground = AccentBrush,
                FontSize = 10, Margin = new Thickness(24, 2, 0, 0) });
        }

        if (!string.IsNullOrWhiteSpace(skill.Description))
        {
            panel.Children.Add(new TextBlock
            {
                Text = skill.Description,
                Foreground = TextMuted,
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 32,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(24, 2, 0, 0)
            });
        }

        void Toggle()
        {
            if (_updatingUi) return;
            if (_selectedIds.Contains(skill.Id, StringComparer.OrdinalIgnoreCase))
                _selectedIds.RemoveAll(id => string.Equals(id, skill.Id, StringComparison.OrdinalIgnoreCase));
            else
                _selectedIds.Add(skill.Id);
            EmitSelectionChanged();
            RebuildList();
        }

        box.Checked += (_, _) => Toggle();
        box.Unchecked += (_, _) => Toggle();
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is CheckBox) return;
            Toggle();
        };
        row.MouseEnter += (_, _) => row.Background = CardHoverBg;
        row.MouseLeave += (_, _) => row.Background = CardBg;

        row.Child = panel;
        return row;
    }

    private UIElement BuildMissingRow(string missingId)
    {
        var row = new Border
        {
            Background = CardBg,
            BorderBrush = WarningBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 6)
        };

        var dock = new DockPanel { LastChildFill = true };
        var removeBtn = new Button
        {
            Content = "Remove",
            Background = Brushes.Transparent,
            Foreground = WarningBrush,
            BorderThickness = new Thickness(0),
            FontSize = 11,
            Cursor = Cursors.Hand
        };
        removeBtn.Click += (_, _) =>
        {
            _selectedIds.RemoveAll(id => string.Equals(id, missingId, StringComparison.OrdinalIgnoreCase));
            EmitSelectionChanged();
            RebuildList();
        };
        DockPanel.SetDock(removeBtn, Dock.Right);

        dock.Children.Add(removeBtn);
        dock.Children.Add(new TextBlock
        {
            Text = $"Missing skill: {missingId}",
            Foreground = WarningBrush,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        });
        row.Child = dock;
        return row;
    }

    private void EmitSelectionChanged()
    {
        SelectionChanged?.Invoke(
            _cardId,
            [.. _selectedIds],
            _ignoreProject,
            _ignoreTeam);
    }

    private static bool MatchesQuery(SkillManifest skill, string query)
    {
        if (string.IsNullOrEmpty(query)) return true;
        return skill.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            || skill.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || skill.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (skill.Category?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
            || skill.Tags.Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    protected override void OnClosed(EventArgs e)
    {
        _library.Changed -= OnLibraryChanged;
        base.OnClosed(e);
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

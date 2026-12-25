using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;
using TextBlock = System.Windows.Controls.TextBlock;
using Button = System.Windows.Controls.Button;
using System.Windows.Threading;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

/// <summary>
/// A borderless, transparent WPF overlay window hosting the interactive in-canvas terminal
/// over the mission agent card's console drawer.
/// </summary>
internal sealed class AgentTerminalOverlayWindow : Window, IDisposable
{
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    // Last window rectangle that was actually pushed to the HWND, in device pixels.
    // Placement is snapped and de-duplicated so a stationary card costs nothing.
    private int _appliedX, _appliedY, _appliedWidth, _appliedHeight;
    private double _appliedDpiX, _appliedDpiY;
    private bool _hasApplied;
    private DispatcherTimer? _resizeSettleTimer;

    private readonly IAgentSessionManager _herdr;
    private IAgentConsolePane _pane;
    private readonly Button _chatButton;
    private readonly Button _terminalButton;
    private readonly TextBlock _statusText;
    private readonly TextBlock _stateText;
    private readonly Border _stateDot;
    private readonly TextBlock _clockText;
    private readonly DispatcherTimer _clockTimer;
    private readonly Border _containerBorder;
    private readonly Grid _rootGrid;
    private double _appliedFontScale;
    private double _appliedFontSize;
    private readonly string? _workingFolder;
    private readonly Action<string>? _fork;
    private readonly Action? _onPopOut;
    private readonly Action? _onDock;
    private AgentExecutionState? _agentState;
    private Func<HerdrSessions.Terminal?>? _observedTerminal;
    private Action? _onCollapse;
    private bool _disposed;
    private bool _isClosing;
    private bool? _pendingAttach;

    private Action<AgentCardTranscriptSummary>? _summaryRelay;

    public event Action? CollapseRequested;
    /// <summary>Forwards the pane's collapsed-card summary to the host.</summary>
    public event Action<AgentCardTranscriptSummary>? TranscriptSummaryChanged;
    public event Action? DetachRequested;
    public event Action? ClearRequested;
    public event Action<AgentConsoleMode>? ModeChangeRequested;

    public Guid CardId { get; }
    public AgentProfile Profile { get; }
    public AgentConsoleMode Mode { get; private set; }
    public IAgentConsolePane ConsolePane => _pane;
    public string StatusText => _statusText.Text;
    public TextBlock StatusTextBlock => _statusText;
    public CanvasRect LastScreenRect { get; private set; }
    internal (Size Folded, Size Expanded)? CardSizes { get; set; }
    public CanvasRect LastDrawerWorld { get; private set; }
    public bool IsBelowLodThreshold { get; private set; }
    public bool IsDisposed => _disposed;
    public bool IsClosing => _isClosing;
    internal Func<ScreenRect?>? DockBounds { get; set; }
    internal Func<bool>? ClampBelowTaskbar { get; set; }

    /// <summary>Number of times window geometry was actually written (diagnostics/tests).</summary>
    internal int PlacementWrites { get; private set; }

    public AgentTerminalOverlayWindow(
        IAgentSessionManager herdr,
        Guid cardId,
        AgentProfile profile,
        Action? onCollapse = null,
        IAgentConsolePane? customPane = null,
        AgentConsoleMode mode = AgentConsoleMode.Terminal,
        string? workingFolder = null,
        Action<string>? fork = null,
        Action? onPopOut = null,
        Action? onDock = null)
    {
        CardId = cardId;
        Profile = profile;
        _herdr = herdr;
        _onCollapse = onCollapse;
        _workingFolder = workingFolder;
        _fork = fork;
        _onPopOut = onPopOut;
        _onDock = onDock;
        Mode = mode;

        // WPF-UI icon glyphs resolve through these dictionaries; without them the SymbolIcon
        // shows squares (the same cause as the drawer).
        Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Dark });
        Resources.MergedDictionaries.Add(new ControlsDictionary());

        Title = mode == AgentConsoleMode.Chat
            ? $"Agent Chat ({profile.DisplayName})"
            : $"Agent Terminal ({profile.DisplayName})";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        FontFamily = new FontFamily("Segoe UI");
        WindowStartupLocation = WindowStartupLocation.Manual;

        // This window hosts a WebView2 child HWND. Layered (AllowsTransparency) windows
        // cannot composite a child HWND reliably and lose hardware acceleration, which
        // shows up as terminal flicker. Keep the window opaque and let DWM composite it.
        SourceInitialized += (_, _) => ApplyTopmostExStyle();
        CanvasZOrder.AttachWpfClampHook(this, () => ClampBelowTaskbar?.Invoke() ?? true);

        Background = MissionControlTheme.Brush("#0A0F1D");
        Resources.Add("ConsoleAction", XamlReader.Parse("""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                   xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
              <Setter Property="Background" Value="Transparent"/>
              <Setter Property="BorderBrush" Value="Transparent"/>
              <Setter Property="Foreground" Value="#CBD5E1"/>
              <Setter Property="Height" Value="28"/>
              <Setter Property="FontSize" Value="12"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="Button">
                    <Border x:Name="Surface" Background="{TemplateBinding Background}"
                            BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" CornerRadius="6">
                      <ContentPresenter VerticalAlignment="Center" HorizontalAlignment="Center"/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property="IsMouseOver" Value="True">
                        <Setter TargetName="Surface" Property="Background" Value="#314765"/>
                      </Trigger>
                      <Trigger Property="IsPressed" Value="True">
                        <Setter TargetName="Surface" Property="Background" Value="#184879"/>
                      </Trigger>
                      <Trigger Property="IsKeyboardFocused" Value="True">
                        <Setter TargetName="Surface" Property="BorderBrush" Value="#FFFFFF"/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            """));

        // The card already identifies the agent. Give the primary header space to view selection.
        _stateDot = new Border
        {
            Width = 7,
            Height = 7,
            CornerRadius = new CornerRadius(3.5),
            Background = StateBrushes[AgentExecutionState.Idle],
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 5, 0),
            ToolTip = "Agent state"
        };
        _stateText = new TextBlock
        {
            Text = "Unknown",
            FontSize = 12,
            Foreground = MissionControlTheme.TextFeedback,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        _statusText = new TextBlock
        {
            Text = Mode == AgentConsoleMode.Chat ? "Chat Transcript" : ">_ Live Terminal Console",
            FontSize = 12,
            Foreground = MissionControlTheme.TextFeedback,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(2, 0, 0, 4)
        };
        _clockText = new TextBlock
        {
            Text = FormatClock(DateTimeOffset.Now),
            FontSize = 12,
            Foreground = MissionControlTheme.TextFeedback,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };

        _chatButton = ModeButton(AgentConsoleMode.Chat, 46);
        _terminalButton = ModeButton(AgentConsoleMode.Terminal, 66);
        UpdateModeSelection();
        var modes = new StackPanel { Orientation = Orientation.Horizontal };
        modes.Children.Add(_chatButton);
        modes.Children.Add(_terminalButton);

        var metadata = new StackPanel
        {
            Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 0, 0),
            ClipToBounds = true, Visibility = Visibility.Collapsed
        };
        metadata.Children.Add(_stateDot);
        metadata.Children.Add(_stateText);
        metadata.Children.Add(_clockText);

        var clearBtn = CreateHeaderButton("M3,5 H17 M7,5 V2 H13 V5 M5,5 L6,17 H14 L15,5 M8.5,8 V14 M11.5,8 V14",
            "Clear the console", "Clear the console", () => ClearRequested?.Invoke());
        var detachBtn = CreateHeaderButton("M9,4 H3 V16 H15 V12 M8,11 L17,2 M11,2 H17 V8",
            "Detach the console", "Detach the console", () =>
            {
                DetachRequested?.Invoke();
                _onCollapse?.Invoke();
            });
        var collapseBtn = CreateHeaderButton("M4,13 L10,7 L16,13",
            "Collapse console", "Collapse the console", () =>
            {
                CollapseRequested?.Invoke();
                _onCollapse?.Invoke();
            });
        var headerButtons = new List<Button> { clearBtn, detachBtn };
        if (_onPopOut is not null)
        {
            headerButtons.Add(CreateHeaderButton("M3,11 V17 H17 V11 M10,13 V2 M5,7 L10,2 L15,7",
                "Open the console in its own window", "Pop out the console", () => _onPopOut()));
        }
        if (_onDock is not null)
        {
            headerButtons.Add(CreateHeaderButton("M9,3 L17,11 M11,5 L6,10 H3 L10,17 V14 L15,9 M6.5,13.5 L2,18",
                "Dock the chat into Mission Control", "Dock into Mission Control", () => _onDock()));
        }
        headerButtons.Add(collapseBtn);

        var rightHeaderStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        foreach (var headerButton in headerButtons) rightHeaderStack.Children.Add(headerButton);

        // One shared clock timer for the header; it only runs while the overlay is visible.
        _clockTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _clockTimer.Tick += (_, _) => _clockText.Text = FormatClock(DateTimeOffset.Now);
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible)
            {
                _clockTimer.Stop();
                return;
            }
            _clockTimer.Start();
            if (_pendingAttach is { } observe) _ = Attach(observe);
        };

        var header = new Grid { Background = MissionControlTheme.WindowBackground };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
        header.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(metadata, 1);
        Grid.SetColumn(rightHeaderStack, 2);
        Grid.SetRow(_statusText, 1);
        Grid.SetColumnSpan(_statusText, 3);
        header.Children.Add(modes);
        header.Children.Add(metadata);
        header.Children.Add(rightHeaderStack);
        header.Children.Add(_statusText);
        header.SizeChanged += (_, e) =>
        {
            double room = e.NewSize.Width - modes.ActualWidth - rightHeaderStack.ActualWidth;
            metadata.Visibility = room >= 100 ? Visibility.Visible : Visibility.Collapsed;
            _clockText.Visibility = room >= 154 ? Visibility.Visible : Visibility.Collapsed;
        };
        var headerContainer = new Border
        {
            Child = header,
            Background = MissionControlTheme.WindowBackground,
            BorderBrush = MissionControlTheme.CardBorder,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(5, 0, 5, 0)
        };

        // 4. Embedded live session UI (terminal or chat transcript)
        _pane = customPane ?? AgentConsolePaneFactory.Create(herdr, cardId, profile, mode, workingFolder);
        _pane.StatusChanged += OnStatusChanged;
        ApplyChatHost();
        ClearRequested += () => _pane.Clear();
        DetachRequested += () => _pane.Disconnect();

        _rootGrid = new Grid();
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        Grid.SetRow(headerContainer, 0);
        Grid.SetRow(_pane.Visual, 1);

        _rootGrid.Children.Add(headerContainer);
        _rootGrid.Children.Add(_pane.Visual);

        _containerBorder = new Border
        {
            Background = Background,
            BorderBrush = MissionControlTheme.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            ClipToBounds = true,
            Child = _rootGrid
        };

        Content = _containerBorder;
        ApplyFontScale();

        Closing += (_, e) =>
        {
            _isClosing = true;
            if (_disposed) return;
            e.Cancel = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
            {
                if (!_disposed) Dispose();
            }));
        };
        Closed += (_, _) => _isClosing = true;

        try
        {
            System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
        }
        catch
        {
            // Ignored in headless/test environments where element host interop may not be available.
        }
    }

    private Button ModeButton(AgentConsoleMode mode, double width)
    {
        var button = new Button
        {
            Style = (Style)FindResource("ConsoleAction"),
            Width = width,
            Content = mode.ToString(),
            ToolTip = $"Switch to {mode}"
        };
        System.Windows.Automation.AutomationProperties.SetName(button, mode.ToString());
        button.Click += (_, _) => { if (Mode != mode) RequestModeChange(); };
        return button;
    }

    private void UpdateModeSelection()
    {
        Select(_chatButton, Mode == AgentConsoleMode.Chat);
        Select(_terminalButton, Mode == AgentConsoleMode.Terminal);

        static void Select(Button button, bool selected)
        {
            button.Background = selected ? MissionControlTheme.AvatarBackground : Brushes.Transparent;
            button.BorderBrush = selected ? MissionControlTheme.AccentBlue : Brushes.Transparent;
            button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
            button.Foreground = selected ? MissionControlTheme.TextPrimary : MissionControlTheme.TextFeedback;
            System.Windows.Automation.AutomationProperties.SetItemStatus(button, selected ? "Selected" : "");
        }
    }

    private Button CreateHeaderButton(string path, string toolTip,
        string accessibleName, Action onClick)
    {
        var button = new Button
        {
            Style = (Style)FindResource("ConsoleAction"),
            Width = 28,
            // The console is its own HWND. Draw the glyph explicitly so its contrast
            // and shape do not depend on the theme of another window's icon font.
            Content = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(path), Stroke = MissionControlTheme.TextSecondary,
                StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Width = 20, Height = 20
            },
            ToolTip = toolTip
        };
        System.Windows.Automation.AutomationProperties.SetName(button, accessibleName);
        button.Click += (_, _) => onClick();
        return button;
    }

    /// <summary>The header clock format. Local time, no locale surprises.</summary>
    internal static string FormatClock(DateTimeOffset now) =>
        now.ToLocalTime().ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);

    internal AgentExecutionState? AgentState => _agentState;

    /// <summary>
    /// Supplies the latest terminal snapshot while the monitor is connected.
    /// </summary>
    internal Func<HerdrSessions.Terminal?>? ObservedTerminal
    {
        get => _observedTerminal;
        set
        {
            _observedTerminal = value;
            RefreshAgentState();
        }
    }

    internal TextBlock ClockText => _clockText;

    internal TextBlock StateText => _stateText;

    internal Border StateDot => _stateDot;

    internal bool IsClockRunning => _clockTimer.IsEnabled;

    /// <summary>
    /// Shows the live agent state in the header. The dot keeps its cached brush, so a status
    /// refresh does not rebuild the header.
    /// </summary>
    internal void SetAgentState(AgentExecutionState state, string? detail = null)
    {
        if (_disposed) return;
        if (!StateBrushes.TryGetValue(state, out var brush))
        {
            _agentState = null;
            SetStateIndicator("Unknown", StateBrushes[AgentExecutionState.Idle]);
            return;
        }
        _agentState = state;
        string label = string.IsNullOrWhiteSpace(detail) ? state.ToString() : detail;
        SetStateIndicator(label, brush);
    }

    /// <summary>Re-reads the host's state provider and repaints the header.</summary>
    internal void RefreshAgentState()
    {
        if (_disposed) return;
        var terminal = _observedTerminal?.Invoke();
        bool live = terminal is { IsLive: true };
        if (live && OverviewManager.TryReportedState(terminal?.AgentState, out var state))
        {
            SetAgentState(state);
            return;
        }
        if (_pane is AgentChatPane { IsBusy: true })
        {
            SetAgentState(AgentExecutionState.Working);
            return;
        }
        _agentState = null;
        live = live || _pane is AgentTerminalPane { HasLiveConnection: true }
            || _pane is AgentChatPane { Source.IsAttached: true };
        SetStateIndicator(live ? "Live" : "Unknown",
            StateBrushes[live ? AgentExecutionState.Live : AgentExecutionState.Idle]);
    }

    private void SetStateIndicator(string label, Brush brush)
    {
        _stateDot.Background = brush;
        _stateText.Text = label;
        System.Windows.Automation.AutomationProperties.SetName(_stateDot, "Agent state: " + label);
    }

    private static readonly Dictionary<AgentExecutionState, SolidColorBrush> StateBrushes = CreateStateBrushes();

    private static Dictionary<AgentExecutionState, SolidColorBrush> CreateStateBrushes()
    {
        var brushes = new Dictionary<AgentExecutionState, SolidColorBrush>();
        foreach (var state in Enum.GetValues<AgentExecutionState>())
        {
            var brush = new SolidColorBrush(TelemetryStatusPill.ColorFor(state));
            brush.Freeze();
            brushes[state] = brush;
        }
        return brushes;
    }

    public void SetStatus(string status) => OnStatusChanged(status);

    /// <summary>
    /// Gives the chat presentation its card folder and its fork path. The terminal pane has no
    /// use for either, so this is a no-op there.
    /// </summary>
    private void ApplyChatHost()
    {
        if (_pane is not AgentChatPane chat) return;
        chat.WorkingFolder = _workingFolder;
        chat.ForkHandler = _fork;
        // A replacement pane takes over the relay; a disposed pane raises nothing.
        _summaryRelay = summary => TranscriptSummaryChanged?.Invoke(summary);
        chat.SummaryChanged += _summaryRelay;
    }

    internal void RequestModeChange()
    {
        if (_disposed) return;
        ModeChangeRequested?.Invoke(Mode == AgentConsoleMode.Chat
            ? AgentConsoleMode.Terminal
            : AgentConsoleMode.Chat);
    }

    /// <summary>
    /// Swaps the embedded presentation without closing the drawer. The caller attaches
    /// the new pane to the same live session afterwards.
    /// </summary>
    public void SetMode(AgentConsoleMode mode)
    {
        if (_disposed || mode == Mode) return;
        Mode = mode;

        _pane.StatusChanged -= OnStatusChanged;
        int index = _rootGrid.Children.IndexOf(_pane.Visual);
        _rootGrid.Children.Remove(_pane.Visual);
        _pane.Dispose();

        _pane = AgentConsolePaneFactory.Create(_herdr, CardId, Profile, mode, _workingFolder);
        _pane.StatusChanged += OnStatusChanged;
        ApplyChatHost();
        _pane.FontSize = PaneFontSize;
        if (index >= 0) _rootGrid.Children.Insert(index, _pane.Visual);
        else _rootGrid.Children.Add(_pane.Visual);
        Grid.SetRow(_pane.Visual, 1);

        UpdateModeSelection();
        _statusText.Visibility = Visibility.Collapsed;
        _statusText.Text = mode == AgentConsoleMode.Chat ? "Chat Transcript" : ">_ Live Terminal Console";
        RefreshAgentState();
        Title = mode == AgentConsoleMode.Chat
            ? $"Agent Chat ({Profile.DisplayName})"
            : $"Agent Terminal ({Profile.DisplayName})";
        _appliedFontScale = 0;
        ApplyFontScale();
    }

    /// <summary>
    /// Applies the current terminal font size to the embedded terminal and to this window's
    /// chrome, so console text and its header stay in proportion when the size changes.
    /// </summary>
    public void ApplyFontScale()
    {
        if (_disposed) return;
        double size = PaneFontSize;
        double scale = AgentCardScale.TerminalFontSize / AgentCardScale.DefaultTerminalFontSize;
        // Chat and terminal sizes move independently, so a change in either one reapplies.
        if (Math.Abs(scale - _appliedFontScale) < 0.001 && Math.Abs(size - _appliedFontSize) < 0.001)
            return;
        _appliedFontScale = scale;
        _appliedFontSize = size;

        // The header's first line (status text "Terminal input enabled" and its chrome) keeps
        // its base size; only the embedded text scales with the card and its own size setting.
        _pane.FontSize = size;
    }

    /// <summary>The chat pane follows the chat size; the terminal pane follows the terminal size.</summary>
    private double PaneFontSize => _pane is AgentChatPane
        ? AgentCardScale.ChatFontSize
        : AgentCardScale.TerminalFontSize;

    private void OnStatusChanged(string status)
    {
        if (_disposed || _isClosing) return;
        if (Dispatcher.CheckAccess())
        {
            if (!_disposed && !_isClosing)
            {
                DisplayStatus(status);
            }
            return;
        }

        try
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                if (!_disposed && !_isClosing)
                {
                    DisplayStatus(status);
                }
            });
        }
        catch (InvalidOperationException) { }
    }

    private void DisplayStatus(string status)
    {
        _statusText.Text = status;
        _statusText.ToolTip = status;
        // Chat already presents its status next to the composer.
        _statusText.Visibility = Mode == AgentConsoleMode.Chat || status == "Terminal input enabled"
            ? Visibility.Collapsed : Visibility.Visible;
        RefreshAgentState();
    }

    public Task Attach(bool observe = false)
    {
        if (_disposed) return Task.CompletedTask;
        // WebView2 needs a visible parent HWND. Defer opening a zoomed-out console
        // until its first usable frame, without reconnecting on subsequent hide/show.
        _pendingAttach = IsVisible ? null : observe;
        return IsVisible ? _pane.Attach(observe) : Task.CompletedTask;
    }

    /// <summary>
    /// Projects the agent card's console drawer from its rendered DIP bounds and positions
    /// the overlay window directly over the in-canvas drawer.
    /// </summary>
    public void UpdatePlacement(CanvasViewTransform transform, CanvasRect cardBounds,
        double dpiX, double dpiY, System.Drawing.Rectangle workingArea) =>
        UpdatePlacement(transform, cardBounds, new DpiScale(dpiX, dpiY), workingArea);

    public void UpdatePlacement(
        CanvasViewTransform transform,
        CanvasRect cardBounds,
        DpiScale dpi,
        System.Drawing.Rectangle workingArea)
    {
        if (_disposed || _isClosing) return;

        // The card is drawn in projected DIPs, with clamped scale at either end of zoom.
        // Deriving an inset in world units instead lets the window cover the card controls.
        if (transform.DpiX != dpi.DpiScaleX || transform.DpiY != dpi.DpiScaleY)
            transform = new CanvasViewTransform(transform.CameraX, transform.CameraY, transform.Zoom,
                transform.Monitor, dpi.DpiScaleX, dpi.DpiScaleY);
        LastScreenRect = TerminalPlacement.ProjectDrawer(transform, cardBounds);
        LastDrawerWorld = LastScreenRect == default ? default : new CanvasRect(
            LastScreenRect.X / transform.Zoom + transform.CameraX,
            LastScreenRect.Y / transform.Zoom + transform.CameraY,
            LastScreenRect.Width / transform.Zoom, LastScreenRect.Height / transform.Zoom);

        var visible = TerminalPlacement.VisibleDrawer(transform, LastScreenRect, workingArea, DockBounds?.Invoke());
        IsBelowLodThreshold = visible == null;
        if (visible is not { } bounds)
        {
            HideOverlay();
            return;
        }

        int x = bounds.X, y = bounds.Y, width = bounds.Width, height = bounds.Height;
        bool dpiChanged = dpi.DpiScaleX != _appliedDpiX || dpi.DpiScaleY != _appliedDpiY;
        bool sizeChanged = !_hasApplied || dpiChanged || width != _appliedWidth || height != _appliedHeight;

        // Nothing moved since the last frame: leave the HWND, the WebView2 controller and
        // the xterm grid completely alone.
        if (!sizeChanged && x == _appliedX && y == _appliedY)
        {
            if (Visibility != Visibility.Visible) ShowOverlay();
            return;
        }

        // WPF applies Left/Top/Width/Height in a single SetWindowPos for the HWND. Do not
        // follow up with a second native call: doubling the geometry work re-composited
        // the terminal and its neighbours every frame.
        try
        {
            Left = x / dpi.DpiScaleX;
            Top = y / dpi.DpiScaleY;
            Width = width / dpi.DpiScaleX;
            Height = height / dpi.DpiScaleY;
        }
        catch (InvalidOperationException)
        {
            return;
        }

        _appliedX = x;
        _appliedY = y;
        _appliedWidth = width;
        _appliedHeight = height;
        _appliedDpiX = dpi.DpiScaleX;
        _appliedDpiY = dpi.DpiScaleY;
        _hasApplied = true;
        PlacementWrites++;

        if (sizeChanged) SuspendTerminalFit();

        if (Visibility != Visibility.Visible) ShowOverlay();
        else if (Opacity < 1) Opacity = 1;
    }

    private void ShowOverlay()
    {
        if (_disposed || _isClosing) return;
        try
        {
            // Placement, attachment and focus all need the actual window state in this
            // dispatcher turn. Setting Window.Visibility alone defers the native show.
            if (!IsVisible) base.Show();
            if (Opacity < 1) Opacity = 1;
        }
        catch (InvalidOperationException) { }
    }

    internal void HideOverlay()
    {
        if (_disposed || _isClosing) return;
        try
        {
            if (Visibility != Visibility.Hidden) Hide();
            if (Opacity != 0) Opacity = 0;
        }
        catch (InvalidOperationException) { }
    }

    /// <summary>
    /// Stops the page from re-fitting its grid (and resizing the remote PTY) on every
    /// intermediate drag/zoom frame. The page re-fits once the geometry goes quiet.
    /// </summary>
    private void SuspendTerminalFit()
    {
        _pane.SetHostResizing(true);
        if (_resizeSettleTimer == null)
        {
            _resizeSettleTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(180)
            };
            _resizeSettleTimer.Tick += (_, _) =>
            {
                _resizeSettleTimer?.Stop();
                if (!_disposed) _pane.SetHostResizing(false);
            };
        }
        _resizeSettleTimer.Stop();
        _resizeSettleTimer.Start();
    }

    /// <summary>
    /// Applies the topmost tool-window ex-style once the HWND exists. The WPF Topmost
    /// property is deliberately left alone so the CanvasLayerCoordinator owns z-order.
    /// </summary>
    private void ApplyTopmostExStyle()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        int ex = PInvoke.GetWindowLong((HWND)hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        int updated = ex | WS_EX_TOPMOST | WS_EX_TOOLWINDOW;
        if (updated == ex) return;
        PInvoke.SetWindowLong((HWND)hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, updated);
    }

    public void SetOwner(IntPtr ownerHwnd)
    {
        if (ownerHwnd != IntPtr.Zero)
        {
            new WindowInteropHelper(this).Owner = ownerHwnd;
        }
    }

    public void SetOwner(Window ownerWindow)
    {
        if (Owner != ownerWindow)
        {
            try
            {
                Owner = ownerWindow;
            }
            catch (InvalidOperationException)
            {
                var ownerHwnd = new WindowInteropHelper(ownerWindow).Handle;
                if (ownerHwnd != IntPtr.Zero)
                    new WindowInteropHelper(this).Owner = ownerHwnd;
            }
        }
    }

    public void Show(System.Windows.Forms.Form? owner)
    {
        if (owner != null && owner.Handle != IntPtr.Zero)
        {
            SetOwner(owner.Handle);
        }
        Show();
    }

    public void RaiseWithoutActivation()
    {
        if (_disposed || _isClosing || !IsVisible) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            CanvasZOrder.PlaceAtCeiling(hwnd, ClampBelowTaskbar?.Invoke() ?? true);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _isClosing = true;
        _onCollapse = null;
        _resizeSettleTimer?.Stop();
        _resizeSettleTimer = null;
        _clockTimer.Stop();
        if (_summaryRelay is { } relay && _pane is AgentChatPane chat) chat.SummaryChanged -= relay;
        _summaryRelay = null;
        _pane.StatusChanged -= OnStatusChanged;
        _pane.Dispose();
        try
        {
            Close();
        }
        catch
        {
        }
    }
}

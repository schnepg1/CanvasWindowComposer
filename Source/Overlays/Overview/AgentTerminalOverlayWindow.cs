using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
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
    private readonly Button _modeButton;
    private readonly TextBlock _statusText;
    private readonly TextBlock _stateText;
    private readonly Border _stateDot;
    private readonly TextBlock _clockText;
    private readonly DispatcherTimer _clockTimer;
    private readonly Border _containerBorder;
    private readonly Border _badgeBorder;
    private readonly TextBlock _badgeText;
    private readonly Grid _headerGrid;
    private readonly Grid _rootGrid;
    private readonly List<Button> _headerButtons = [];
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
    public CanvasRect LastDrawerWorld { get; private set; }
    public bool IsBelowLodThreshold { get; private set; }
    public bool IsDisposed => _disposed;
    public bool IsClosing => _isClosing;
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
        WindowStartupLocation = WindowStartupLocation.Manual;

        // This window hosts a WebView2 child HWND. Layered (AllowsTransparency) windows
        // cannot composite a child HWND reliably and lose hardware acceleration, which
        // shows up as terminal flicker. Keep the window opaque and let DWM composite it.
        SourceInitialized += (_, _) => ApplyTopmostExStyle();
        CanvasZOrder.AttachWpfClampHook(this, () => ClampBelowTaskbar?.Invoke() ?? true);

        var accentColor = (Color)ColorConverter.ConvertFromString(profile.AccentColorHex);
        var accentBrush = new SolidColorBrush(accentColor);
        accentBrush.Freeze();
        var subtleBorderBrush = new SolidColorBrush(Color.FromArgb(160, accentColor.R, accentColor.G, accentColor.B));
        subtleBorderBrush.Freeze();
        var darkBg = new SolidColorBrush(Color.FromRgb(10, 15, 29)); // #0A0F1D (matches TerminalBg in MissionCardLayer)
        darkBg.Freeze();
        Background = darkBg;

        var headerBg = new SolidColorBrush(Color.FromArgb(240, 15, 23, 42)); // #0F172A
        headerBg.Freeze();
        var headerBorder = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255));
        headerBorder.Freeze();

        // 1. Agent initials badge
        string initial = profile.Id switch
        {
            "codex" => "C",
            "claude" => "CC",
            "gemini" => "G",
            "aider" => "A",
            "opencode" => "O",
            _ => profile.DisplayName.Length > 0 ? profile.DisplayName[..1] : "A"
        };

        _badgeText = new TextBlock
        {
            Text = initial,
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _badgeBorder = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Color.FromArgb(45, accentColor.R, accentColor.G, accentColor.B)),
            BorderBrush = subtleBorderBrush,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0),
            Child = _badgeText
        };

        // 2. Live agent state, status text and a local clock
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
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)), // #94A3B8
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        };
        _statusText = new TextBlock
        {
            Text = Mode == AgentConsoleMode.Chat ? "Chat Transcript" : ">_ Live Terminal Console",
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)), // #94A3B8
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(2, 0, 0, 4)
        };
        _clockText = new TextBlock
        {
            Text = FormatClock(DateTimeOffset.Now),
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromRgb(148, 163, 184)), // #94A3B8
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };

        var leftHeaderStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        leftHeaderStack.Children.Add(_badgeBorder);
        leftHeaderStack.Children.Add(_stateDot);
        leftHeaderStack.Children.Add(_stateText);
        leftHeaderStack.Children.Add(_clockText);

        // 3. Icon buttons. Each carries a tooltip and an accessible name.
        _modeButton = CreateHeaderButton(
            Mode == AgentConsoleMode.Chat ? SymbolRegular.Keyboard20 : SymbolRegular.DocumentText20,
            Mode == AgentConsoleMode.Chat ? "Switch to terminal console" : "Switch to chat transcript",
            "Switch console view",
            RequestModeChange);
        var clearBtn = CreateHeaderButton(SymbolRegular.ArrowSync20,
            "Clear the console", "Clear the console", () => ClearRequested?.Invoke());
        var detachBtn = CreateHeaderButton(SymbolRegular.ArrowExport20,
            "Detach the console", "Detach the console", () =>
            {
                DetachRequested?.Invoke();
                _onCollapse?.Invoke();
            });
        var collapseBtn = CreateHeaderButton(SymbolRegular.Dismiss20,
            "Collapse console", "Collapse the console", () =>
            {
                CollapseRequested?.Invoke();
                _onCollapse?.Invoke();
            });
        collapseBtn.Width = 20;
        var headerButtons = new List<Button> { _modeButton, clearBtn, detachBtn, collapseBtn };
        if (_onPopOut is not null)
        {
            headerButtons.Add(CreateHeaderButton(SymbolRegular.ArrowExportUp20,
                "Open the console in its own window", "Pop out the console", () => _onPopOut()));
        }
        if (_onDock is not null)
        {
            headerButtons.Add(CreateHeaderButton(SymbolRegular.Pin20,
                "Dock the chat into Mission Control", "Dock into Mission Control", () => _onDock()));
        }
        _headerButtons.AddRange(headerButtons);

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
            if (IsVisible) _clockTimer.Start();
            else _clockTimer.Stop();
        };

        _headerGrid = new Grid
        {
            Background = headerBg,
            Margin = new Thickness(0)
        };
        _headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _headerGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
        _headerGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(rightHeaderStack, 1);
        Grid.SetRow(_statusText, 1);
        Grid.SetColumnSpan(_statusText, 2);
        _headerGrid.Children.Add(leftHeaderStack);
        _headerGrid.Children.Add(rightHeaderStack);
        _headerGrid.Children.Add(_statusText);

        var headerContainer = new Border
        {
            Child = _headerGrid,
            BorderBrush = headerBorder,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(6, 0, 4, 0)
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
            Background = darkBg,
            BorderBrush = subtleBorderBrush,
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

    private static Button CreateHeaderButton(SymbolRegular symbol, string toolTip,
        string accessibleName, Action onClick)
    {
        var button = new Button
        {
            Content = new SymbolIcon(symbol)
            {
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            },
            ToolTip = toolTip,
            FontSize = 10,
            Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(2, 0, 2, 0),
            Focusable = false,
            Cursor = System.Windows.Input.Cursors.Hand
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

        _modeButton.Content = new SymbolIcon(mode == AgentConsoleMode.Chat ? SymbolRegular.Keyboard20 : SymbolRegular.DocumentText20)
        {
            FontSize = 13,
            Foreground = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _modeButton.ToolTip = mode == AgentConsoleMode.Chat
            ? "Switch to terminal console"
            : "Switch to chat transcript";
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
                _statusText.Text = status;
                RefreshAgentState();
            }
            return;
        }

        try
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
            {
                if (!_disposed && !_isClosing)
                {
                    _statusText.Text = status;
                    RefreshAgentState();
                }
            });
        }
        catch (InvalidOperationException) { }
    }

    public Task Attach(bool observe = false)
    {
        if (_disposed) return Task.CompletedTask;
        return _pane.Attach(observe);
    }

    /// <summary>
    /// Projects the agent card's console drawer bounds through transform.WorldToScreen and positions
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

        var drawerWorld = MissionCardLayout.TerminalDrawerRect(cardBounds);
        LastDrawerWorld = drawerWorld;

        var screenRect = transform.WorldToScreen(drawerWorld);
        LastScreenRect = screenRect;

        double heightDips = screenRect.Height / dpi.DpiScaleY;

        // LOD Zoom threshold: hide or set opacity 0 when zoomed out below threshold
        // (transform.Zoom < 0.35 or card drawer height in screen DIPs < 60) so Direct2D handles LOD smoothly.
        if (transform.Zoom < 0.35 || heightDips < 60)
        {
            IsBelowLodThreshold = true;
            HideOverlay();
            return;
        }

        IsBelowLodThreshold = false;

        // Working area check: if completely outside visible area, hide it
        var area = workingArea.IsEmpty
            ? new CanvasRect(transform.Monitor.X, transform.Monitor.Y, transform.Monitor.Width, transform.Monitor.Height)
            : new CanvasRect(workingArea.X, workingArea.Y, workingArea.Width, workingArea.Height);

        if (screenRect.Right < area.X || screenRect.X > area.Right ||
            screenRect.Bottom < area.Y || screenRect.Y > area.Bottom)
        {
            HideOverlay();
            return;
        }

        // Snap to whole device pixels. Sub-pixel geometry would turn every canvas frame
        // into a WebView2 bounds update (synchronous IPC plus a full re-raster) and an
        // xterm re-fit, which is what made the console flicker while the camera moved.
        int x = (int)Math.Round(screenRect.X);
        int y = (int)Math.Round(screenRect.Y);
        int width = Math.Max(1, (int)Math.Round(screenRect.Width));
        int height = Math.Max(1, (int)Math.Round(screenRect.Height));
        bool dpiChanged = dpi.DpiScaleX != _appliedDpiX || dpi.DpiScaleY != _appliedDpiY;
        bool sizeChanged = !_hasApplied || dpiChanged || width != _appliedWidth || height != _appliedHeight;

        // Nothing moved since the last frame: leave the HWND, the WebView2 controller and
        // the xterm grid completely alone.
        if (!sizeChanged && x == _appliedX && y == _appliedY)
        {
            if (Visibility != Visibility.Visible) ShowOverlay();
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

        if (sizeChanged) SuspendTerminalFit();

        if (Visibility != Visibility.Visible) ShowOverlay();
        else if (Opacity < 1) Opacity = 1;
    }

    private void ShowOverlay()
    {
        if (_disposed || _isClosing) return;
        try
        {
            if (Visibility != Visibility.Visible) Visibility = Visibility.Visible;
            if (Opacity < 1) Opacity = 1;
        }
        catch (InvalidOperationException) { }
    }

    private void HideOverlay()
    {
        if (_disposed || _isClosing) return;
        try
        {
            if (Visibility != Visibility.Hidden) Visibility = Visibility.Hidden;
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

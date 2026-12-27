using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using CanvasDesktop.Ai;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;
using Button = Wpf.Ui.Controls.Button;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace CanvasDesktop.Overlays;

/// <summary>
/// The Fluent chat presentation of a live agent card. It shares the terminal's
/// transport through <see cref="IChatTranscriptSource"/> and never resizes the PTY.
/// </summary>
internal sealed class AgentChatPane : Grid, IAgentConsolePane
{
    private const int MaximumComposerLength = 10_000;
    // A draft keeps the last prompts the user sent, oldest first, so ↑ walks a bounded list.
    private const int MaximumHistoryEntries = 50;
    private const int MaximumCompletionEntries = 200;
    private const int MaximumFilesToScan = 4_000;
    private static readonly string[] SlashCommands = ["/clear", "/stop", "/retry", "/fork", "/copy"];
    private static readonly TimeSpan CoalesceInterval = TimeSpan.FromMilliseconds(120);

    private const string ChatButtonStyles = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                            xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml">
          <Style x:Key="ChatButton" TargetType="{x:Type ui:Button}">
            <Setter Property="Background" Value="#30445E"/>
            <Setter Property="Foreground" Value="#F8FAFC"/>
            <Setter Property="BorderBrush" Value="#7187A3"/>
            <Setter Property="BorderThickness" Value="1"/>
            <Setter Property="Template">
              <Setter.Value>
                <ControlTemplate TargetType="{x:Type ui:Button}">
                  <Border x:Name="Chrome" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}"
                          BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="6" Padding="{TemplateBinding Padding}">
                    <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" RecognizesAccessKey="True"/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Chrome" Property="Background" Value="#49637F"/></Trigger>
                    <Trigger Property="IsPressed" Value="True"><Setter TargetName="Chrome" Property="Background" Value="#20344B"/></Trigger>
                    <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Chrome" Property="BorderBrush" Value="#F8FAFC"/><Setter TargetName="Chrome" Property="BorderThickness" Value="2"/></Trigger>
                    <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Chrome" Property="Background" Value="#263140"/><Setter Property="Foreground" Value="#94A3B8"/><Setter TargetName="Chrome" Property="BorderBrush" Value="#526175"/></Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </Setter.Value>
            </Setter>
          </Style>
          <Style x:Key="ChatPrimaryButton" TargetType="{x:Type ui:Button}" BasedOn="{StaticResource ChatButton}">
            <Setter Property="Background" Value="#175B9E"/><Setter Property="BorderBrush" Value="#83BFFF"/>
          </Style>
          <Style x:Key="ChatDangerButton" TargetType="{x:Type ui:Button}" BasedOn="{StaticResource ChatButton}">
            <Setter Property="Background" Value="#71313B"/><Setter Property="BorderBrush" Value="#E69BA5"/>
          </Style>
        </ResourceDictionary>
        """;

    private readonly Guid _cardId;
    private readonly AgentProfile _profile;
    private readonly IChatTranscriptSource _source;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ObservableCollection<ChatEntry> _items = [];
    private readonly Dictionary<Guid, int> _itemIndex = [];
    private readonly ListBox _transcript;
    private readonly TextBox _composer;
    private readonly Button _send;
    private readonly Button _stop;
    private readonly TextBlock _status;
    private readonly Button _jump;
    private readonly Border _fileStrip;
    private readonly TextBlock _fileStripLabel;
    private readonly WrapPanel _fileStripItems;
    private readonly Border _searchBar;
    private readonly TextBox _searchBox;
    private readonly TextBlock _searchCount;
    private readonly ComboBox _roleFilter;
    private readonly TextBlock _emptyState;
    private readonly TextBlock _sizeHint;
    private readonly Button _attach;
    private readonly Border _completionPanel;
    private readonly ListBox _completionList;
    private readonly List<string> _completionItems = [];
    private readonly List<string> _history = [];
    private readonly List<ChatEntry> _searchMatches = [];
    private readonly ICollectionView _view;
    private readonly HashSet<AgentChatEntryView> _liveViews = [];
    private List<string> _folderFiles = [];
    private string? _folderFilesFor;
    private string _completionToken = "";
    private int _completionIndex = -1;
    private int _historyIndex;
    private string _historyDraft = "";
    private string _searchTerm = "";
    private int _searchIndex = -1;
    private DispatcherTimer? _coalesceTimer;
    private DispatcherTimer? _busyTimer;
    private DateTimeOffset? _turnStartedAt;
    private TimeSpan? _lastTurnDuration;
    private int _refreshQueued;
    private long _fileRevision = long.MinValue;
    // The prompt whose turn the next send replaces, or null. Null means "no edit in progress".
    private Guid? _pendingEditId;
    private Action<string>? _forkHandler;
    private bool _attached;
    private bool _observing;
    private bool _sending;
    private bool _stickToBottom = true;
    private bool _disposed;
    private double _fontSize = AgentCardScale.ChatFontSize;

    public AgentChatPane(IAgentSessionManager herdr, Guid cardId, AgentProfile profile,
        IChatTranscriptSource? customSource = null, string? workingFolder = null)
    {
        _cardId = cardId;
        WorkingFolder = workingFolder;
        _profile = profile;
        _source = customSource ?? new HerdrChatTranscriptSource(herdr, cardId);

        Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Dark });
        Resources.MergedDictionaries.Add(new ControlsDictionary());
        Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(ChatButtonStyles));
        Background = MissionControlTheme.WindowBackground;
        ClipToBounds = true;
        System.Windows.Documents.TextElement.SetFontFamily(this, AgentChatEntryView.ProseFont);

        // The default view only filters rows. It never rebuilds the transcript.
        _view = new System.Windows.Data.ListCollectionView(_items);
        _transcript = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = MissionControlTheme.TextPrimary,
            Padding = new Thickness(8, 3, 8, 3),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ItemsSource = _view
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_transcript, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_transcript, ScrollBarVisibility.Auto);
        VirtualizingPanel.SetIsVirtualizing(_transcript, true);
        VirtualizingPanel.SetVirtualizationMode(_transcript, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(_transcript, true);
        VirtualizingPanel.SetScrollUnit(_transcript, ScrollUnit.Pixel);
        _transcript.ItemTemplate = BuildItemTemplate();
        _transcript.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnScrollChanged));

        _composer = new TextBox
        {
            PlaceholderText = $"Message {profile.DisplayName}…",
            FontFamily = AgentChatEntryView.ProseFont,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 5, 6, 5),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 140,
            MinHeight = 36,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxLength = MaximumComposerLength,
            FontSize = 13,
            Margin = new Thickness(0)
        };
        System.Windows.Automation.AutomationProperties.SetName(_composer, "Message " + profile.DisplayName);
        _composer.IsTabStop = true;
        _composer.TabIndex = 0;
        _composer.PreviewKeyDown += OnComposerPreviewKeyDown;
        // The shortcuts also work from a focused transcript row, not only the composer.
        PreviewKeyDown += OnPanePreviewKeyDown;
        _composer.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler(OnComposerTextChanged));

        _attach = new Button
        {
            Content = ActionLabel(SymbolRegular.Attach20, "Attach"),
            Appearance = ControlAppearance.Secondary,
            FontSize = 12,
            Height = 30,
            MinWidth = 0,
            Padding = new Thickness(8, 2, 8, 2),
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Left,
            ToolTip = "Add a file path to the prompt as context",
            Focusable = true,
            IsTabStop = true,
            TabIndex = 1
        };
        _attach.Style = (Style)FindResource("ChatButton");
        System.Windows.Automation.AutomationProperties.SetName(_attach, "Attach a file as context");
        _attach.Click += (_, _) => PromptAttachFile();

        _send = new Button
        {
            Content = ActionLabel(SymbolRegular.ArrowUp20, "Send"),
            FontSize = 12,
            Height = 30,
            Padding = new Thickness(10, 2, 10, 2),
            ToolTip = "Send (Enter) · New line (Shift+Enter)",
            HorizontalAlignment = HorizontalAlignment.Right,
            Appearance = ControlAppearance.Primary,
            MinWidth = 62,
            Margin = new Thickness(6, 0, 0, 0),
            IsEnabled = false,
            Focusable = true,
            IsTabStop = true,
            TabIndex = 2
        };
        _send.Style = (Style)FindResource("ChatPrimaryButton");
        System.Windows.Automation.AutomationProperties.SetName(_send, "Send the prompt");
        _send.Click += async (_, _) => await SendAsync();
        _stop = new Button
        {
            Content = ActionLabel(SymbolRegular.Stop20, "Stop"),
            FontSize = 12,
            Height = 30,
            Padding = new Thickness(10, 2, 10, 2),
            ToolTip = "Stop this turn (Esc)",
            HorizontalAlignment = HorizontalAlignment.Right,
            Visibility = Visibility.Collapsed,
            Appearance = ControlAppearance.Secondary,
            MinWidth = 56,
            Margin = new Thickness(6, 0, 0, 0),
            IsEnabled = false,
            Focusable = true,
            IsTabStop = true,
            TabIndex = 3
        };
        _stop.Style = (Style)FindResource("ChatDangerButton");
        System.Windows.Automation.AutomationProperties.SetName(_stop, "Stop the running turn");
        _stop.Click += async (_, _) => await StopAsync();

        // The text box gets the entire width. Send and Stop share one action slot.
        var buttonRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        buttonRow.ColumnDefinitions.Add(new ColumnDefinition());
        buttonRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_send, 1);
        Grid.SetColumn(_stop, 1);
        buttonRow.Children.Add(_attach);
        buttonRow.Children.Add(_send);
        buttonRow.Children.Add(_stop);

        var composerRow = new StackPanel();
        composerRow.Children.Add(_composer);
        composerRow.Children.Add(buttonRow);

        var composerBorder = new Border
        {
            Background = MissionControlTheme.CardBackground,
            BorderBrush = MissionControlTheme.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(8, 0, 8, 4),
            Padding = new Thickness(6, 4, 6, 4),
            Child = composerRow
        };

        _status = new TextBlock
        {
            Text = "Enter or Ctrl+Enter sends · Shift+Enter adds a line · ↑ history · Ctrl+F search · Ctrl+Shift+C copy · Esc stops",
            FontSize = 11,
            Foreground = MissionControlTheme.TextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _jump = new Button
        {
            Content = "Jump to latest",
            Appearance = ControlAppearance.Secondary,
            FontSize = 11,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(8, 0, 0, 0),
            Visibility = Visibility.Collapsed,
            Focusable = true,
            IsTabStop = true,
            TabIndex = 4
        };
        _jump.Style = (Style)FindResource("ChatButton");
        System.Windows.Automation.AutomationProperties.SetName(_jump, "Jump to the latest message");
        _jump.Click += (_, _) => ScrollToEnd();

        _sizeHint = new TextBlock
        {
            FontSize = 11,
            Foreground = MissionControlTheme.WarningText,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 8, 0),
            Visibility = Visibility.Collapsed
        };
        var statusRow = new Grid { Margin = new Thickness(10, 0, 10, 3) };
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_status, 0);
        Grid.SetColumn(_sizeHint, 1);
        Grid.SetColumn(_jump, 2);
        statusRow.Children.Add(_status);
        statusRow.Children.Add(_sizeHint);
        statusRow.Children.Add(_jump);

        _fileStripLabel = new TextBlock
        {
            FontSize = 11,
            Foreground = MissionControlTheme.TextSecondary,
            Margin = new Thickness(0, 0, 0, 4),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        _fileStripItems = new WrapPanel { Orientation = Orientation.Horizontal };
        var fileStripStack = new StackPanel { Orientation = Orientation.Vertical };
        fileStripStack.Children.Add(_fileStripLabel);
        fileStripStack.Children.Add(_fileStripItems);
        _fileStrip = new Border
        {
            Background = MissionControlTheme.BannerBackground,
            BorderBrush = MissionControlTheme.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(8, 0, 8, 4),
            Padding = new Thickness(6),
            Visibility = Visibility.Collapsed,
            Child = fileStripStack
        };

        // A short hint replaces the blank list before the first prompt.
        _emptyState = new TextBlock
        {
            Text = $"Ask {_profile.DisplayName} anything.\n"
                + "Enter or Ctrl+Enter sends · Shift+Enter adds a line · ↑ recalls your last prompt · "
                + "Ctrl+F searches · Ctrl+Shift+C copies the last answer · Esc stops",
            FontSize = 12,
            Foreground = MissionControlTheme.TextMuted,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(24, 0, 24, 0),
            IsHitTestVisible = false
        };
        var transcriptHost = new Grid();
        transcriptHost.Children.Add(_transcript);
        transcriptHost.Children.Add(_emptyState);

        // Search and the role filter live in one collapsible bar above the transcript.
        _searchBox = new TextBox
        {
            PlaceholderText = "Search the transcript",
            FontSize = 12,
            MinWidth = 120,
            Margin = new Thickness(0, 0, 6, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(_searchBox, "Search the transcript");
        _searchBox.TextChanged += (_, _) => UpdateSearchMatches();
        _searchBox.PreviewKeyDown += OnSearchKeyDown;
        _searchCount = new TextBlock
        {
            FontSize = 11,
            Foreground = MissionControlTheme.TextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 58
        };
        _roleFilter = new ComboBox { FontSize = 12, Width = 96, Margin = new Thickness(0, 0, 6, 0) };
        System.Windows.Automation.AutomationProperties.SetName(_roleFilter, "Show rows by role");
        foreach (var role in new[] { "All", "User", "Assistant", "Tool" })
            _roleFilter.Items.Add(role);
        _roleFilter.SelectedIndex = 0;
        _roleFilter.SelectionChanged += (_, _) => ApplyRoleFilter();
        var searchClose = new Button
        {
            Content = "Close",
            Appearance = ControlAppearance.Secondary,
            FontSize = 11,
            MinWidth = 0,
            Padding = new Thickness(6, 1, 6, 1)
        };
        searchClose.Style = (Style)FindResource("ChatButton");
        searchClose.Click += (_, _) => CloseSearch();
        var searchGrid = new Grid { Margin = new Thickness(10, 0, 10, 4) };
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        searchGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_searchBox, 0);
        Grid.SetColumn(_searchCount, 1);
        Grid.SetColumn(_roleFilter, 2);
        Grid.SetColumn(searchClose, 3);
        searchGrid.Children.Add(_searchBox);
        searchGrid.Children.Add(_searchCount);
        searchGrid.Children.Add(_roleFilter);
        searchGrid.Children.Add(searchClose);
        _searchBar = new Border
        {
            Background = MissionControlTheme.BannerBackground,
            BorderBrush = MissionControlTheme.CardBorder,
            BorderThickness = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(0, 4, 0, 4),
            Visibility = Visibility.Collapsed,
            Child = searchGrid
        };

        // Keep completion in the console's visual tree so its host owns layout and z-order.
        _completionList = new ListBox { MaxHeight = 160, FontSize = 12, BorderThickness = new Thickness(0) };
        System.Windows.Automation.AutomationProperties.SetName(_completionList, "File and command completions");
        _completionPanel = new Border
        {
            Background = MissionControlTheme.CardBackground,
            BorderBrush = MissionControlTheme.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(4),
            Margin = new Thickness(4, 0, 4, 2),
            MinWidth = 180,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Visibility = Visibility.Collapsed,
            Child = _completionList
        };

        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_searchBar, 0);
        Grid.SetRow(transcriptHost, 1);
        Grid.SetRow(_fileStrip, 2);
        Grid.SetRow(composerBorder, 3);
        Grid.SetRow(statusRow, 4);
        Children.Add(_searchBar);
        Children.Add(transcriptHost);
        Children.Add(_fileStrip);
        Children.Add(composerBorder);
        Children.Add(statusRow);
        Grid.SetRow(_completionPanel, 1);
        Children.Add(_completionPanel);

        _coalesceTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = CoalesceInterval
        };
        _coalesceTimer.Tick += (_, _) => OnCoalesceTick();

        _source.Changed += OnSourceChanged;
        _source.StatusChanged += OnSourceStatusChanged;

        _historyIndex = _history.Count;
        RestoreDraft();
    }

    private static StackPanel ActionLabel(SymbolRegular icon, string label)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new SymbolIcon(icon)
        {
            FontSize = 16, Foreground = MissionControlTheme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0)
        });
        row.Children.Add(new TextBlock
        {
            Text = label, FontFamily = AgentChatEntryView.ProseFont,
            FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center
        });
        return row;
    }

    public FrameworkElement Visual => this;
    public event Action<string>? StatusChanged;

    internal IChatTranscriptSource Source => _source;
    internal ListBox Transcript => _transcript;
    internal TextBox Composer => _composer;
    internal Button AttachButton => _attach;
    internal Button SendButton => _send;
    internal Button StopButton => _stop;
    internal bool IsSendEnabled => _send.IsEnabled;
    internal bool IsStopEnabled => _stop.IsEnabled;

    /// <summary>
    /// One busy state for the whole pane: a send in flight, a prompt the engine still awaits,
    /// a streaming answer or a running tool step. Stop is offered only while this is true.
    /// </summary>
    internal bool IsBusy => _sending || _source.Engine.IsBusy
        || _items.Any(item => item.Streaming || item.ToolState == ChatToolStepState.Running);

    internal bool IsBusyTimerRunning => _busyTimer?.IsEnabled == true;

    /// <summary>The clock the busy indicator reads; tests replace it to keep elapsed stable.</summary>
    internal Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    internal TimeSpan? LastTurnDuration => _lastTurnDuration;

    internal string StatusText => _status.Text;

    /// <summary>The card working folder that changed-file paths are resolved against.</summary>
    internal string? WorkingFolder
    {
        get => _workingFolder;
        set
        {
            _workingFolder = value;
            // The file list of the previous folder is stale now; it is rebuilt on demand.
            _folderFilesFor = null;
        }
    }

    /// <summary>
    /// Reads the folder at the moment a path is resolved. A host whose folder field can change
    /// after the pane was created (Mission Control) sets this instead of a snapshot.
    /// </summary>
    internal Func<string?>? WorkingFolderProvider { get; set; }

    /// <summary>
    /// The folder this pane resolves paths and file completions against right now. A live
    /// provider wins over the snapshot, because the host field can change after creation.
    /// </summary>
    private string? CurrentFolder => WorkingFolderProvider?.Invoke() ?? _workingFolder;

    /// <summary>The transcript view; it filters rows without rebuilding the collection.</summary>
    internal ICollectionView ItemsView => _view;

    /// <summary>The sent prompts, oldest first, bounded. ↑ and ↓ walk this list.</summary>
    internal IReadOnlyList<string> History => _history;

    /// <summary>The completion entries of the open `@` or `/` popup, in display order.</summary>
    internal IReadOnlyList<string> CompletionItems => _completionItems;

    /// <summary>True while a completion is pending, whether or not a host window shows the palette panel.</summary>
    internal bool IsCompletionOpen => _completionPanel.Visibility == Visibility.Visible;

    internal double ComposerMaxHeight => _composer.MaxHeight;

    internal TextBlock SizeHint => _sizeHint;

    internal TextBlock EmptyState => _emptyState;

    internal bool IsSearchOpen => _searchBar.Visibility == Visibility.Visible;

    internal TextBox SearchBox => _searchBox;
    internal ComboBox RoleFilter => _roleFilter;
    internal Button JumpButton => _jump;

    /// <summary>The collapsed-card summary of this transcript, as last published.</summary>
    internal AgentCardTranscriptSummary Summary => _summary;

    /// <summary>Raised when the summary changed. The host forwards it to the runtime coordinator.</summary>
    internal event Action<AgentCardTranscriptSummary>? SummaryChanged;

    private bool _suppressComposerEvents;
    private string? _workingFolder;
    private AgentCardTranscriptSummary _summary = AgentCardTranscriptSummary.Empty;

    /// <summary>Opens a resolved file path; replaceable so tests do not touch the shell.</summary>
    internal Func<string, bool>? FileOpener { get; set; }

    /// <summary>
    /// Creates a forked card from the transcript prefix. Null when the host cannot fork, which
    /// hides the action instead of showing a dead button.
    /// </summary>
    internal Action<string>? ForkHandler
    {
        get => _forkHandler;
        set
        {
            _forkHandler = value;
            UpdateLiveActions();
        }
    }

    /// <summary>True while the coalesce timer runs; it drives streaming text and step durations.</summary>
    internal bool IsAnimating => _coalesceTimer?.IsEnabled == true;

    internal Border FileStrip => _fileStrip;

    /// <summary>The realized entry views, in no particular order.</summary>
    internal IReadOnlyCollection<AgentChatEntryView> LiveViews => _liveViews;

    /// <summary>Applies pending engine changes now. Used by tests without a live source.</summary>
    internal void Refresh() => RefreshNow();

    public double FontSize
    {
        get => _fontSize;
        set
        {
            _fontSize = Math.Clamp(value, AgentCardScale.MinimumChatFontSize,
                AgentCardScale.MaximumChatFontSize);
            _transcript.FontSize = _fontSize;
            _composer.FontSize = Math.Max(12, _fontSize - 1);
            _status.FontSize = Math.Max(10, _fontSize - 3);
            _fileStripLabel.FontSize = Math.Max(10, _fontSize - 2);
            // The prompt bubbles are measured from text, so a size change must re-fit them.
            foreach (var view in _liveViews) view.RefreshFontMetrics();
        }
    }

    public async Task Attach(bool observe)
    {
        if (_disposed) return;
        // Attaching or watching starts a new view of the session, so an unfinished edit
        // must not stay armed across it.
        CancelPendingEdit();
        // The Chat↔Terminal toggle disposes this pane; bring the unsent text back.
        RestoreDraft();
        _observing = observe;
        UpdateInputState();
        try
        {
            Status(observe ? "Watching live" : "Reading history…");
            await _source.Attach(observe, _lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (InvalidOperationException ex)
        {
            _source.Engine.AppendSystem(ex.Message);
            Status(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.ComponentModel.Win32Exception
            or System.Text.Json.JsonException or ArgumentException or KeyNotFoundException
            or System.Runtime.InteropServices.COMException)
        {
            _source.Engine.AppendSystem(ex.Message);
            Status(ex.Message);
        }
        finally
        {
            RefreshAttachment();
            RefreshNow();
        }
    }

    public void Disconnect()
    {
        if (_disposed) return;
        CancelPendingEdit();
        SaveDraft();
        // A detached pane must not keep a one-second timer alive.
        _busyTimer?.Stop();
        _turnStartedAt = null;
        _attached = false;
        _source.Disconnect();
        UpdateInputState();
    }

    public void Clear()
    {
        if (_disposed) return;
        CancelPendingEdit();
        _source.Clear();
        // The stored draft text belongs to the transcript that was just cleared.
        AgentChatDraftStore.Save(_cardId, "", _history);
        RefreshNow();
    }

    /// <summary>Chat reflows in WPF; the remote PTY is never resized.</summary>
    public void SetHostResizing(bool resizing) { }

    /// <summary>
    /// The composer key map: Enter or Ctrl+Enter sends, Shift+Enter is a new line, ↑/↓ walk
    /// the history or move inside an open completion, Escape closes a popup or stops a turn,
    /// Ctrl+F opens the search bar and Ctrl+Shift+C copies the last answer.
    /// </summary>
    internal bool HandleComposerKey(Key key, ModifierKeys modifiers)
    {
        bool control = (modifiers & ModifierKeys.Control) != 0;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;

        if (control && key == Key.F) { ToggleSearch(); return true; }
        if (control && shift && key == Key.C) { CopyLastAnswer(); return true; }
        if (key == Key.Escape)
        {
            if (IsCompletionOpen) { CloseCompletion(); return true; }
            if (IsSearchOpen) { CloseSearch(); return true; }
            if (IsBusy) { _ = StopAsync(); return true; }
            return false;
        }
        if (key is Key.Up or Key.Down)
        {
            if (IsCompletionOpen) { MoveCompletion(key == Key.Up ? -1 : 1); return true; }
            return RecallHistory(key == Key.Up ? -1 : 1);
        }
        if (key != Key.Enter || shift) return false;
        // Enter sends only when no completion is pending; there it accepts the entry.
        if (IsCompletionOpen) { AcceptCompletion(); return true; }
        _ = SendAsync();
        return true;
    }

    private void OnComposerPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleComposerKey(e.Key, e.KeyboardDevice.Modifiers)) e.Handled = true;
    }

    /// <summary>
    /// The pane-level shortcuts. They return false from <see cref="HandleComposerKey"/> for
    /// everything else, so typing inside a text host still reaches the control.
    /// </summary>
    private void OnPanePreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        if (HandlePaneKey(e.Key, e.KeyboardDevice.Modifiers)) e.Handled = true;
    }

    /// <summary>
    /// Shortcuts that work while a transcript row (not the composer) has focus. They mirror
    /// the composer map so a user never has to click back into the text box to send or stop.
    /// </summary>
    internal bool HandlePaneKey(Key key, ModifierKeys modifiers)
    {
        bool control = (modifiers & ModifierKeys.Control) != 0;
        bool shift = (modifiers & ModifierKeys.Shift) != 0;
        if (control && key == Key.F) { ToggleSearch(); return true; }
        if (control && shift && key == Key.C) { CopyLastAnswer(); return true; }
        if (control && key == Key.Enter) { _ = SendAsync(); return true; }
        if (key == Key.Escape)
        {
            if (IsCompletionOpen) { CloseCompletion(); return true; }
            if (IsSearchOpen) { CloseSearch(); return true; }
            if (IsBusy) { _ = StopAsync(); return true; }
        }
        return false;
    }

    private async Task SendAsync()
        => await SendTextAsync(_composer.Text, clearComposer: true);

    /// <summary>
    /// The one send path. A pending edit truncates the old prompt and its answer first, so the
    /// edited text replaces the turn instead of appending a duplicate.
    /// </summary>
    private async Task SendTextAsync(string text, bool clearComposer = false)
    {
        if (_disposed || _sending || !_attached || _observing) return;
        if (string.IsNullOrWhiteSpace(text)) return;

        _sending = true;
        _turnStartedAt ??= Clock();
        UpdateInputState();
        UpdateBusyIndicator();
        try
        {
            if (_pendingEditId is { } editId)
            {
                _pendingEditId = null;
                _source.Engine.TruncateFrom(editId);
            }
            await _source.SendAsync(text, _lifetime.Token);
            RememberPrompt(text);
            if (!_disposed && clearComposer)
            {
                _suppressComposerEvents = true;
                _composer.Text = "";
                _suppressComposerEvents = false;
                UpdateSizeHint();
                CloseCompletion();
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            _source.Engine.AppendSystem(ex.Message);
            // The turn never started delivering an answer, so do not let the duration status
            // replace the failure message.
            _turnStartedAt = null;
            Status(ex.Message);
        }
        finally
        {
            _sending = false;
            if (!_disposed)
            {
                UpdateInputState();
                UpdateBusyIndicator();
            }
        }
    }

    /// <summary>
    /// Starts or stops the one-second busy indicator. Nothing here runs per delta: the timer
    /// only rewrites the status line, and it stops as soon as the turn is idle.
    /// </summary>
    private void UpdateBusyIndicator()
    {
        if (_disposed) return;
        if (IsBusy)
        {
            _turnStartedAt ??= Clock();
            if (_busyTimer is null)
            {
                _busyTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
                {
                    Interval = TimeSpan.FromSeconds(1)
                };
                _busyTimer.Tick += (_, _) => UpdateWorkingStatus();
            }
            if (!_busyTimer.IsEnabled) _busyTimer.Start();
            UpdateWorkingStatus();
            return;
        }

        _busyTimer?.Stop();
        if (_turnStartedAt is not { } started) return;
        // Prefer the transcript's own answer timing; the local clock is the fallback for a
        // turn that produced no assistant row at all.
        _lastTurnDuration = CurrentTurnAnswerDuration() ?? NonNegative(Clock() - started);
        _turnStartedAt = null;
        // A turn with no output still ends and still reports its duration.
        Status("Answered in " + AgentChatLayout.FormatDuration(_lastTurnDuration.Value));
        PublishSummary();
    }

    private void UpdateWorkingStatus()
    {
        if (_disposed || !IsBusy || _turnStartedAt is not { } started) return;
        _status.Text = HasAnswerThisTurn()
            ? "Working " + AgentChatLayout.FormatElapsed(NonNegative(Clock() - started))
            : "Thinking…";
    }

    private static TimeSpan NonNegative(TimeSpan value) => value < TimeSpan.Zero ? TimeSpan.Zero : value;

    /// <summary>The duration of the newest answer in the current turn, if the transcript has one.</summary>
    private TimeSpan? CurrentTurnAnswerDuration()
    {
        for (int index = _items.Count - 1; index >= 0; index--)
        {
            var item = _items[index];
            if (item.Role == ChatRole.User) return null;
            if (item.Role is ChatRole.Assistant or ChatRole.History && item.Duration is { } duration)
                return NonNegative(duration);
        }
        return null;
    }

    /// <summary>True once the current turn has some answer text, so the indicator moves on.</summary>
    private bool HasAnswerThisTurn()
    {
        for (int index = _items.Count - 1; index >= 0; index--)
        {
            var item = _items[index];
            if (item.Role == ChatRole.User) return false;
            if (item.Role is ChatRole.Assistant or ChatRole.History && item.Text.Length > 0) return true;
        }
        return false;
    }

    internal Task RetryEntryAsync(ChatEntry entry) => RetryAsync(entry);

    internal void EditEntry(ChatEntry entry) => BeginEdit(entry);

    internal void ForkEntry(ChatEntry entry) => Fork(entry);

    /// <summary>The changed-file chips of the current turn, in display order.</summary>
    internal IReadOnlyList<Button> FileChips => _fileStripItems.Children.OfType<Button>().ToArray();

    private async Task RetryAsync(ChatEntry entry)
    {
        if (_disposed || _sending || !_attached || _observing) return;
        if (_source.Engine.FindPrecedingPrompt(entry.Id) is not { Length: > 0 } prompt) return;
        // Retry is its own operation; it must not carry an earlier Edit into this send.
        CancelPendingEdit();
        _source.Engine.MarkSuperseded(entry.Id);
        await SendTextAsync(prompt);
    }

    private void BeginEdit(ChatEntry entry)
    {
        if (_disposed || entry.Role != ChatRole.User) return;
        _composer.Text = entry.Text;
        _pendingEditId = entry.Id;
        _composer.Focus();
        Status("Edit the prompt, then Send to replace that turn.");
    }

    /// <summary>
    /// Ends an edit without sending. Every path that leaves an edit unfinished calls this:
    /// detach, watch, clear, retry, a transcript reset and an emptied composer. A cue that
    /// outlives its turn would truncate a later, unrelated prompt with no warning.
    /// </summary>
    private void CancelPendingEdit()
    {
        if (_pendingEditId is null) return;
        _pendingEditId = null;
        Status("Edit cancelled. Send a prompt to continue.");
    }

    private void OnComposerTextChanged(object sender, TextChangedEventArgs e)
    {
        // An emptied composer is no longer an edit of the old prompt.
        if (string.IsNullOrWhiteSpace(_composer.Text)) CancelPendingEdit();
        // Persist on every keystroke, so pop-out/dock handover never loses unsent text.
        SaveDraft();
        if (_suppressComposerEvents) return;
        UpdateSizeHint();
        UpdateCompletion();
    }

    private void UpdateSizeHint()
    {
        int length = _composer.Text.Length;
        int threshold = (int)(MaximumComposerLength * 0.8);
        if (length >= MaximumComposerLength)
        {
            _sizeHint.Text = "Prompt too large";
            _sizeHint.Visibility = Visibility.Visible;
        }
        else if (length >= threshold)
        {
            _sizeHint.Text = $"{length} / {MaximumComposerLength} characters";
            _sizeHint.Visibility = Visibility.Visible;
        }
        else
        {
            _sizeHint.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Appends a file path to the prompt as explicit context. There is no upload.</summary>
    internal void AttachFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _disposed) return;
        string text = _composer.Text.TrimEnd();
        _suppressComposerEvents = true;
        _composer.Text = (text.Length == 0 ? "" : text + "\n\n") + "Attached file: " + path;
        _suppressComposerEvents = false;
        _composer.CaretIndex = _composer.Text.Length;
        UpdateSizeHint();
        _composer.Focus();
    }

    private void PromptAttachFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Attach a file as context",
            CheckFileExists = true
        };
        try
        {
            if (dialog.ShowDialog() == true) AttachFile(dialog.FileName);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Status("Could not open the file picker.");
        }
    }

    /// <summary>
    /// Walks the sent-prompt history. A draft that is not yet sent is kept aside, so walking
    /// back to it restores exactly what the user typed.
    /// </summary>
    private bool RecallHistory(int delta)
    {
        if (_history.Count == 0) return false;
        if (_historyIndex >= _history.Count)
        {
            _historyIndex = _history.Count;
            _historyDraft = _composer.Text;
        }

        int next = Math.Clamp(_historyIndex + delta, 0, _history.Count);
        if (next == _historyIndex) return true;
        _historyIndex = next;
        string text = next == _history.Count ? _historyDraft : _history[next];
        _suppressComposerEvents = true;
        _composer.Text = text;
        _suppressComposerEvents = false;
        _composer.CaretIndex = text.Length;
        UpdateSizeHint();
        return true;
    }

    /// <summary>Opens the `@` file list or the `/` palette when the composer asks for one.</summary>
    private void UpdateCompletion()
    {
        string text = _composer.Text;
        if (text.StartsWith("/", StringComparison.Ordinal) && !text.Contains(' ') && !text.Contains('\n'))
        {
            ShowCompletion(SlashCommands
                .Where(command => command.StartsWith(text, StringComparison.OrdinalIgnoreCase))
                .ToArray());
            return;
        }

        int at = text.LastIndexOf('@');
        if (at >= 0)
        {
            string token = text[(at + 1)..];
            if (!token.Any(char.IsWhiteSpace) && !token.Contains('\n'))
            {
                _completionToken = token;
                ShowCompletion(CompleteFiles(token));
                return;
            }
        }
        CloseCompletion();
    }

    /// <summary>
    /// Files under the card folder, relative, sorted and capped. The list is scanned once per
    /// folder, so typing `@` never walks the folder on every keystroke.
    /// </summary>
    internal IReadOnlyList<string> CompleteFiles(string prefix)
    {
        var files = FolderFiles();
        if (prefix.Length == 0) return files.Take(MaximumCompletionEntries).ToArray();
        return files.Where(file => file.Contains(prefix, StringComparison.OrdinalIgnoreCase))
            .Take(MaximumCompletionEntries).ToArray();
    }

    private IReadOnlyList<string> FolderFiles()
    {
        string? folder = CurrentFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return [];
        if (string.Equals(_folderFilesFor, folder, StringComparison.OrdinalIgnoreCase)) return _folderFiles;

        var found = new List<string>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                if (found.Count >= MaximumFilesToScan) break;
                string relative = Path.GetRelativePath(folder, path);
                if (relative.StartsWith("..", StringComparison.Ordinal)) continue;
                found.Add(relative.Replace('\\', '/'));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            // An unreadable subfolder must not break the composer.
        }
        found.Sort(StringComparer.OrdinalIgnoreCase);
        _folderFiles = found;
        _folderFilesFor = folder;
        return _folderFiles;
    }

    private void ShowCompletion(IReadOnlyList<string> items)
    {
        _completionItems.Clear();
        _completionItems.AddRange(items.Take(MaximumCompletionEntries));
        _completionIndex = _completionItems.Count > 0 ? 0 : -1;
        _completionList.ItemsSource = null;
        _completionList.ItemsSource = _completionItems;
        _completionList.SelectedIndex = _completionIndex;
        _completionPanel.Visibility = _completionItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CloseCompletion()
    {
        _completionItems.Clear();
        _completionIndex = -1;
        _completionToken = "";
        _completionPanel.Visibility = Visibility.Collapsed;
        _completionList.ItemsSource = null;
    }

    private void MoveCompletion(int delta)
    {
        if (_completionItems.Count == 0) return;
        _completionIndex = (_completionIndex + delta + _completionItems.Count) % _completionItems.Count;
        _completionList.SelectedIndex = _completionIndex;
        _completionList.ScrollIntoView(_completionItems[_completionIndex]);
    }

    /// <summary>Puts the selected completion into the composer. A slash entry runs its action.</summary>
    internal void AcceptCompletion()
    {
        if (_completionItems.Count == 0) return;
        string pick = _completionList.SelectedItem as string
            ?? _completionItems[Math.Clamp(_completionIndex, 0, _completionItems.Count - 1)];
        if (pick.StartsWith("/", StringComparison.Ordinal))
        {
            _suppressComposerEvents = true;
            _composer.Text = "";
            _suppressComposerEvents = false;
            CloseCompletion();
            if (!RunSlashCommand(pick)) Status(pick + " does nothing without a finished answer.");
            return;
        }

        string text = _composer.Text;
        int at = text.LastIndexOf('@');
        _suppressComposerEvents = true;
        _composer.Text = at >= 0 ? text[..(at + 1)] + pick + " " : text + pick + " ";
        _suppressComposerEvents = false;
        _composer.CaretIndex = _composer.Text.Length;
        CloseCompletion();
        UpdateSizeHint();
    }

    /// <summary>The fixed slash palette: it maps only to actions the pane already has.</summary>
    private bool RunSlashCommand(string command) => command switch
    {
        "/clear" => ClearAndReport(),
        "/stop" => StopAndReport(),
        "/retry" => LastAssistant() is { } answer && RetryAndReport(answer),
        "/fork" => LastEntry() is { } entry && ForkAndReport(entry),
        "/copy" => CopyLastAnswer(),
        _ => false
    };

    private bool ClearAndReport()
    {
        Clear();
        return true;
    }

    private bool StopAndReport()
    {
        _ = StopAsync();
        return true;
    }

    private bool RetryAndReport(ChatEntry entry)
    {
        _ = RetryAsync(entry);
        return true;
    }

    private bool ForkAndReport(ChatEntry entry)
    {
        Fork(entry);
        return true;
    }

    private ChatEntry? LastAssistant() =>
        _items.LastOrDefault(item => item.Role is ChatRole.Assistant or ChatRole.History);

    private ChatEntry? LastEntry() =>
        _items.LastOrDefault(item => item.Role is ChatRole.Assistant or ChatRole.History or ChatRole.User);

    /// <summary>Copies the last answer text. A locked clipboard is normal on Windows.</summary>
    internal bool CopyLastAnswer()
    {
        if (LastAssistant() is not { } entry || entry.Text.Length == 0) return false;
        try
        {
            Clipboard.SetText(entry.Text);
            return true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException
            or ThreadStateException)
        {
            return false;
        }
    }

    internal void ToggleSearch()
    {
        if (IsSearchOpen)
        {
            CloseSearch();
            return;
        }
        _searchBar.Visibility = Visibility.Visible;
        _searchBox.Focus();
    }

    internal void CloseSearch()
    {
        _searchBar.Visibility = Visibility.Collapsed;
        _searchTerm = "";
        _searchMatches.Clear();
        _searchIndex = -1;
        _searchCount.Text = "";
        // Closing the bar clears the row highlight it created.
        _transcript.SelectedItem = null;
        _suppressComposerEvents = true;
        _searchBox.Text = "";
        _suppressComposerEvents = false;
    }

    private void UpdateSearchMatches()
    {
        _searchTerm = _searchBox.Text.Trim();
        _searchMatches.Clear();
        var role = SelectedRole;
        if (_searchTerm.Length > 0)
        {
            foreach (var entry in _items)
                if (entry.Text.Contains(_searchTerm, StringComparison.OrdinalIgnoreCase)
                    && (role is null || MatchesRole(entry, role.Value)))
                    _searchMatches.Add(entry);
        }
        _searchIndex = -1;
        _searchCount.Text = _searchTerm.Length == 0 ? ""
            : _searchMatches.Count == 0 ? "No matches"
            : $"{_searchMatches.Count} matches";
        _transcript.SelectedItem = null;
    }

    /// <summary>Number of entries the current search can step through (after the role filter).</summary>
    internal int SearchMatchCount => _searchMatches.Count;

    internal bool StepSearch(int direction)
    {
        if (_searchMatches.Count == 0) return false;
        _searchIndex = (_searchIndex + direction + _searchMatches.Count) % _searchMatches.Count;
        var entry = _searchMatches[_searchIndex];
        _stickToBottom = false;
        _transcript.SelectedItem = entry;
        _transcript.ScrollIntoView(entry);
        _searchCount.Text = $"{_searchIndex + 1}/{_searchMatches.Count}";
        return true;
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            StepSearch((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseSearch();
            e.Handled = true;
        }
    }

    /// <summary>Shows only rows of one role. The filter never rebuilds the transcript.</summary>
    internal void SelectRoleFilter(string role)
    {
        _roleFilter.SelectedIndex = role switch
        {
            "User" => 1,
            "Assistant" => 2,
            "Tool" => 3,
            _ => 0
        };
    }

    private void ApplyRoleFilter()
    {
        ChatRole? role = _roleFilter.SelectedIndex switch
        {
            1 => ChatRole.User,
            2 => ChatRole.Assistant,
            3 => ChatRole.Tool,
            _ => null
        };
        if (role is null)
        {
            _view.Filter = null;
        }
        else
        {
            var selected = role.Value;
            _view.Filter = item => item is ChatEntry entry && MatchesRole(entry, selected);
        }
        _view.Refresh();
        if (IsSearchOpen) UpdateSearchMatches();
    }

    /// <summary>The active role filter, or null when every role is visible.</summary>
    private ChatRole? SelectedRole => _roleFilter.SelectedIndex switch
    {
        1 => ChatRole.User,
        2 => ChatRole.Assistant,
        3 => ChatRole.Tool,
        _ => null
    };

    private static bool MatchesRole(ChatEntry entry, ChatRole role) => role switch
    {
        ChatRole.User => entry.Role == ChatRole.User,
        ChatRole.Assistant => entry.Role is ChatRole.Assistant or ChatRole.History or ChatRole.FileDiff,
        ChatRole.Tool => entry.Role is ChatRole.Tool or ChatRole.System,
        _ => true
    };

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateComposerHeight();
    }

    /// <summary>
    /// The composer grows with its text up to about 40% of the pane, then scrolls. The old
    /// fixed 140 DIP stop is gone; the pane height is the only limit.
    /// </summary>
    private void UpdateComposerHeight()
    {
        if (ActualHeight <= 0) return;
        _composer.MaxHeight = Math.Max(36, Math.Min(Math.Round(ActualHeight * 0.4), ActualHeight - 108));
    }

    private bool _saveDraftOnDispose = true;

    /// <summary>Remembers the composer and its history while this pane is detached or disposed.</summary>
    internal void SaveDraft()
    {
        if (_disposed) return;
        AgentChatDraftStore.Save(_cardId, _composer.Text, _history);
    }

    /// <summary>
    /// Hands draft ownership to another pane during a pop-out/dock transition. After this,
    /// disposing this pane (which happens when its host closes) no longer overwrites the
    /// store with the text it held at retirement time.
    /// </summary>
    internal void RetireDraftOwnership() => _saveDraftOnDispose = false;

    /// <summary>
    /// Replaces this pane's composer with the latest stored draft for its card. Used when a
    /// handover focuses an already-open pane so edits made in the other host are not lost.
    /// </summary>
    internal void ReloadDraftFromStore()
    {
        if (AgentChatDraftStore.Get(_cardId) is not { } draft) return;
        if (_history.Count == 0) _history.AddRange(draft.History);
        _historyIndex = _history.Count;
        _suppressComposerEvents = true;
        _composer.Text = draft.Text;
        _suppressComposerEvents = false;
        _composer.CaretIndex = _composer.Text.Length;
        UpdateSizeHint();
        UpdateCompletion();
    }

    /// <summary>
    /// Adds a sent prompt to the history. Only sent prompts enter it, so a recalled prompt
    /// that is edited before sending cannot corrupt the list.
    /// </summary>
    private void RememberPrompt(string text)
    {
        string trimmed = text.Trim();
        if (trimmed.Length == 0) return;
        if (_history.Count == 0 || !string.Equals(_history[^1], trimmed, StringComparison.Ordinal))
        {
            _history.Add(trimmed);
            if (_history.Count > MaximumHistoryEntries) _history.RemoveAt(0);
        }
        _historyIndex = _history.Count;
        _historyDraft = "";
        SaveDraft();
    }

    private void UpdateEmptyState() =>
        _emptyState.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Recomputes the collapsed-card summary from the transcript, once per change, and never
    /// in the card render pass. An equal summary is not republished.
    /// </summary>
    private void PublishSummary()
    {
        var summary = BuildSummary();
        if (summary == _summary) return;
        _summary = summary;
        SummaryChanged?.Invoke(summary);
    }

    private AgentCardTranscriptSummary BuildSummary()
    {
        ChatEntry? last = null;
        int steps = 0;
        for (int index = _items.Count - 1; index >= 0; index--)
        {
            var item = _items[index];
            if (item.Role == ChatRole.User) break;
            if (item.Role == ChatRole.Tool) steps++;
            if (last is null && item.Role is ChatRole.Assistant or ChatRole.History && item.Text.Length > 0)
                last = item;
        }
        return new(LastNonEmptyLine(last?.Text), steps, _lastTurnDuration ?? last?.Duration);
    }

    private static string LastNonEmptyLine(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (int index = lines.Length - 1; index >= 0; index--)
        {
            string trimmed = lines[index].Trim();
            if (trimmed.Length > 0) return trimmed;
        }
        return "";
    }

    private void RestoreDraft()
    {
        if (AgentChatDraftStore.Get(_cardId) is not { } draft) return;
        if (_history.Count == 0) _history.AddRange(draft.History);
        _historyIndex = _history.Count;
        if (_composer.Text.Length != 0 || draft.Text.Length == 0) return;
        _suppressComposerEvents = true;
        _composer.Text = draft.Text;
        _suppressComposerEvents = false;
        _composer.CaretIndex = _composer.Text.Length;
        UpdateSizeHint();
        UpdateCompletion();
    }

    private void OnEntryViewLoaded(object sender, RoutedEventArgs e)
    {
        if (_disposed || sender is not AgentChatEntryView view || !_liveViews.Add(view)) return;
        view.RetryRequested += OnEntryRetryRequested;
        view.EditRequested += OnEntryEditRequested;
        view.ForkRequested += OnEntryForkRequested;
        view.Unloaded += OnEntryViewUnloaded;
        UpdateLiveActions();
    }

    private void OnEntryViewUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not AgentChatEntryView view) return;
        view.Unloaded -= OnEntryViewUnloaded;
        view.RetryRequested -= OnEntryRetryRequested;
        view.EditRequested -= OnEntryEditRequested;
        view.ForkRequested -= OnEntryForkRequested;
        _liveViews.Remove(view);
    }

    private void OnEntryRetryRequested(object? sender, EventArgs e)
    {
        if (sender is AgentChatEntryView { Entry: { } entry }) _ = RetryAsync(entry);
    }

    private void OnEntryEditRequested(object? sender, EventArgs e)
    {
        if (sender is AgentChatEntryView { Entry: { } entry }) BeginEdit(entry);
    }

    private void OnEntryForkRequested(object? sender, EventArgs e)
    {
        if (sender is AgentChatEntryView { Entry: { } entry }) Fork(entry);
    }

    private void Fork(ChatEntry entry)
    {
        if (_disposed || _forkHandler is not { } fork) return;
        if (_source.Engine.ForkTranscript(entry.Id) is not { Length: > 0 } prefix) return;
        fork(prefix);
        Status("Forked a new agent card from this transcript.");
    }

    private void UpdateLiveActions()
    {
        if (_disposed || _liveViews.Count == 0) return;
        bool busy = _sending || _items.Any(item => item.Streaming || item.ToolState == ChatToolStepState.Running);
        bool fork = _forkHandler is not null;
        foreach (var view in _liveViews)
        {
            view.ActionsEnabled = !busy;
            view.ForkVisible = fork;
        }
    }

    private async Task StopAsync()
    {
        if (_disposed || !_attached || _observing) return;
        try
        {
            await _source.CancelAsync(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        UpdateInputState();
    }

    private void UpdateInputState()
    {
        if (_disposed) return;
        bool interactive = _attached && !_observing;
        bool busy = IsBusy;
        _composer.IsEnabled = _attached;
        // Send and Stop are a pair: exactly one of them is offered at a time.
        _send.IsEnabled = interactive && !busy;
        _stop.IsEnabled = interactive && busy;
        _stop.Visibility = _stop.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        _send.Visibility = _stop.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
        UpdateLiveActions();
    }

    private void RefreshAttachment()
    {
        if (_disposed) return;
        bool justAttached = !_attached && _source.IsAttached;
        _attached = _source.IsAttached;
        if (!justAttached || _observing) return;
        // The source's Attach task owns the connection until it ends, so focus on the
        // live transition rather than when that task finally returns.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!_disposed && _composer.IsEnabled && Window.GetWindow(this) is { IsActive: true })
                _composer.Focus();
        }));
    }

    private void OnSourceChanged()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        try
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
            {
                Interlocked.Exchange(ref _refreshQueued, 0);
                RefreshAttachment();
                RefreshNow();
            }));
        }
        catch (InvalidOperationException)
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
        }
    }

    private void OnSourceStatusChanged(string message)
    {
        if (_disposed) return;
        if (Dispatcher.CheckAccess())
        {
            Status(message);
            return;
        }
        try
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
            {
                if (!_disposed) Status(message);
            }));
        }
        catch (InvalidOperationException) { }
    }

    private void OnCoalesceTick()
    {
        if (_disposed) return;
        _source.Engine.Tick(DateTimeOffset.UtcNow);
        RefreshNow();
        var now = DateTimeOffset.UtcNow;
        foreach (var view in _liveViews) view.RefreshElapsed(now);
    }

    private void RefreshNow()
    {
        if (_disposed) return;
        bool added = false;
        foreach (var delta in _source.Engine.DrainDeltas())
        {
            if (delta.Kind == ChatTranscriptChangeKind.Reset)
            {
                // The edited turn is gone with the reset, so the cue cannot survive it.
                CancelPendingEdit();
                _items.Clear();
                _itemIndex.Clear();
                _fileRevision = long.MinValue;
                added = true;
                continue;
            }
            if (delta.Kind == ChatTranscriptChangeKind.Remove)
            {
                // Cancel before the index lookup: an entry that is already gone must not
                // leave a stale edit cue armed for the next, unrelated prompt.
                if (delta.Entry is { } candidate && _pendingEditId == candidate.Id) CancelPendingEdit();
                if (delta.Entry is not { } removed || !_itemIndex.TryGetValue(removed.Id, out int at)) continue;
                _items.RemoveAt(at);
                Reindex();
                _fileRevision = long.MinValue;
                continue;
            }
            if (delta.Entry is not { } entry) continue;
            if (_itemIndex.TryGetValue(entry.Id, out int index))
            {
                _items[index] = entry;
            }
            else
            {
                _itemIndex[entry.Id] = _items.Count;
                _items.Add(entry);
                added = true;
            }
            ApplyStatus(entry);
        }

        UpdateInputState();
        UpdateTimer();
        UpdateFileChanges();
        UpdateLiveActions();
        UpdateBusyIndicator();
        UpdateEmptyState();
        if (IsSearchOpen) UpdateSearchMatches();
        PublishSummary();
        if (added) ScrollToEndIfSticky();
    }

    private void Reindex()
    {
        _itemIndex.Clear();
        for (int index = 0; index < _items.Count; index++) _itemIndex[_items[index].Id] = index;
    }

    /// <summary>
    /// Rebuilds the per-turn changed-file strip. The engine revision gates the work, so a
    /// 120 ms tick with no transcript change costs one long compare.
    /// </summary>
    private void UpdateFileChanges()
    {
        long revision = _source.Engine.Revision;
        if (revision == _fileRevision) return;
        _fileRevision = revision;

        var files = _source.Engine.CurrentTurnFileChanges();
        _fileStripItems.Children.Clear();
        if (files.Count == 0)
        {
            _fileStripLabel.Text = "";
            _fileStrip.Visibility = Visibility.Collapsed;
            return;
        }

        int insertions = files.Sum(file => file.Insertions);
        int deletions = files.Sum(file => file.Deletions);
        _fileStripLabel.Text = $"{files.Count} file{(files.Count == 1 ? "" : "s")} changed  +{insertions}  -{deletions}";
        foreach (var file in files) _fileStripItems.Children.Add(CreateFileChip(file));
        _fileStrip.Visibility = Visibility.Visible;
    }

    private Button CreateFileChip(ChatFileChange file)
    {
        var chip = new Button
        {
            Content = $"{Path.GetFileName(file.Path)} +{file.Insertions} -{file.Deletions}",
            Appearance = ControlAppearance.Secondary,
            FontSize = 11,
            Padding = new Thickness(6, 1, 6, 1),
            Margin = new Thickness(0, 0, 4, 0),
            MinWidth = 0,
            ToolTip = file.Path
        };
        chip.Click += (_, _) => ShowFileDiff(file);
        return chip;
    }

    private void ShowFileDiff(ChatFileChange file)
    {
        if (_disposed) return;
        _source.Engine.AppendFileDiff(file.Path, file.DiffText);
        // A card without a working folder cannot resolve any path. Say that plainly instead
        // of blaming the path, which is what a false "outside the card folder" did.
        if (string.IsNullOrWhiteSpace(CurrentFolder))
            Status($"Diff shown. This card has no working folder, so {file.Path} was not opened.");
        else if (ResolveFilePath(file.Path) is { } full)
            OpenFile(full, file.Path);
        else
            Status($"Diff shown. {file.Path} is outside the card folder, so it was not opened.");
        RefreshNow();
    }

    private void OpenFile(string fullPath, string relative)
    {
        try
        {
            if (FileOpener is { } opener) opener(fullPath);
            else CanvasDesktop.Agent.AiServices.OpenFile(fullPath);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
            or InvalidOperationException or IOException or NotSupportedException)
        {
            Status("Could not open " + relative);
        }
    }

    /// <summary>
    /// Resolves a changed-file path inside the card working folder. An absolute path, a
    /// <c>..</c> segment or a path that escapes the folder never opens.
    /// </summary>
    internal string? ResolveFilePath(string relative)
    {
        if (CurrentFolder is not { } folder || string.IsNullOrWhiteSpace(relative)) return null;
        string trimmed = relative.Replace('\\', '/').Trim();
        if (trimmed.Length == 0 || Path.IsPathRooted(trimmed)) return null;
        foreach (var segment in trimmed.Split('/'))
        {
            if (segment == "..") return null;
        }

        string root = Path.GetFullPath(folder);
        string combined = Path.GetFullPath(Path.Combine(root, trimmed));
        string prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        return File.Exists(combined) ? combined : null;
    }

    private void ApplyStatus(ChatEntry entry)
    {
        switch (entry.Role)
        {
            case ChatRole.System:
                Status(entry.Text);
                break;
            case ChatRole.User when entry.Delivery is not (ChatDelivery.None or ChatDelivery.Pending):
                Status(DeliveryLabel(entry.Delivery));
                break;
            case ChatRole.Assistant when entry.Streaming:
                Status("Streaming…");
                break;
        }
    }

    private void UpdateTimer()
    {
        // One pane timer covers streaming text, partial lines and the live duration of a
        // running tool step. It also runs while a sent prompt is pending, because the
        // answer can arrive without a newline (a redrawing TUI) and still must show live.
        bool streaming = IsBusy
            || _items.Any(item => item.Streaming || item.ToolState == ChatToolStepState.Running);
        if (streaming)
        {
            if (_coalesceTimer is { IsEnabled: false }) _coalesceTimer.Start();
        }
        else
        {
            _coalesceTimer?.Stop();
        }
    }

    private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.ExtentHeightChange > 0 && _stickToBottom)
        {
            ScrollToEnd();
            return;
        }
        if (e.VerticalChange == 0 && e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0) return;
        double distance = e.ExtentHeight - e.VerticalOffset - e.ViewportHeight;
        _stickToBottom = distance <= 24;
        _jump.Visibility = _stickToBottom ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ScrollToEndIfSticky()
    {
        if (!_stickToBottom || _items.Count == 0) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
        {
            if (!_disposed && _stickToBottom && _items.Count > 0)
                _transcript.ScrollIntoView(_items[^1]);
        }));
    }

    private void ScrollToEnd()
    {
        if (_items.Count == 0) return;
        _stickToBottom = true;
        _jump.Visibility = Visibility.Collapsed;
        _transcript.ScrollIntoView(_items[^1]);
    }

    private void Status(string message)
    {
        if (_disposed) return;
        _status.Text = message;
        StatusChanged?.Invoke(message);
    }

    private static string DeliveryLabel(ChatDelivery delivery) => delivery switch
    {
        ChatDelivery.Accepted => "Delivered",
        ChatDelivery.Rejected => "Rejected",
        ChatDelivery.Unconfirmed => "Unconfirmed",
        ChatDelivery.TooLarge => "Prompt too large",
        ChatDelivery.Cancelled => "Cancelled",
        ChatDelivery.Busy => "Agent busy",
        ChatDelivery.ConfirmationRequired => "Confirmation required",
        ChatDelivery.SessionUnavailable => "No live terminal",
        _ => ""
    };

    private DataTemplate BuildItemTemplate()
    {
        var factory = new FrameworkElementFactory(typeof(AgentChatEntryView));
        factory.SetBinding(AgentChatEntryView.EntryProperty, new System.Windows.Data.Binding());
        // Loaded is a direct event on the row itself, so the factory can wire it without a
        // per-tick search for realized views.
        factory.AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler(OnEntryViewLoaded));
        return new DataTemplate { VisualTree = factory };
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_saveDraftOnDispose) SaveDraft();
        _disposed = true;
        _source.Changed -= OnSourceChanged;
        _source.StatusChanged -= OnSourceStatusChanged;
        _composer.PreviewKeyDown -= OnComposerPreviewKeyDown;
        _composer.RemoveHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler(OnComposerTextChanged));
        try { _lifetime.Cancel(); } catch (ObjectDisposedException) { }
        _coalesceTimer?.Stop();
        _coalesceTimer = null;
        _busyTimer?.Stop();
        _busyTimer = null;
        foreach (var view in _liveViews)
        {
            view.RetryRequested -= OnEntryRetryRequested;
            view.EditRequested -= OnEntryEditRequested;
            view.ForkRequested -= OnEntryForkRequested;
            view.Unloaded -= OnEntryViewUnloaded;
        }
        _liveViews.Clear();
        _source.Dispose();
        _transcript.ItemsSource = null;
        _items.Clear();
        _itemIndex.Clear();
        _lifetime.Dispose();
    }
}

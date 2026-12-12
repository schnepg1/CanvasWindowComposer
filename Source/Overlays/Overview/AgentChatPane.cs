using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    private static readonly TimeSpan CoalesceInterval = TimeSpan.FromMilliseconds(120);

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
    private readonly HashSet<AgentChatEntryView> _liveViews = [];
    private DispatcherTimer? _coalesceTimer;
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
        Background = MissionControlTheme.WindowBackground;

        _transcript = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = MissionControlTheme.TextPrimary,
            Padding = new Thickness(8),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ItemsSource = _items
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
            PlaceholderText = "Send a prompt to start the chat.",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 140,
            MinHeight = 36,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxLength = MaximumComposerLength,
            FontSize = 13,
            Margin = new Thickness(0)
        };
        _composer.PreviewKeyDown += OnComposerPreviewKeyDown;
        _composer.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler(OnComposerTextChanged));

        _send = new Button
        {
            Content = "Send",
            Appearance = ControlAppearance.Primary,
            MinWidth = 62,
            Margin = new Thickness(6, 0, 0, 0),
            IsEnabled = false,
            Focusable = false
        };
        _send.Click += async (_, _) => await SendAsync();
        _stop = new Button
        {
            Content = "Stop",
            Appearance = ControlAppearance.Secondary,
            MinWidth = 56,
            Margin = new Thickness(6, 0, 0, 0),
            IsEnabled = false,
            Focusable = false
        };
        _stop.Click += async (_, _) => await StopAsync();

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        buttonRow.Children.Add(_send);
        buttonRow.Children.Add(_stop);

        var composerRow = new Grid();
        composerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        composerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_composer, 0);
        Grid.SetColumn(buttonRow, 1);
        composerRow.Children.Add(_composer);
        composerRow.Children.Add(buttonRow);

        var composerBorder = new Border
        {
            Background = MissionControlTheme.CardBackground,
            BorderBrush = MissionControlTheme.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Margin = new Thickness(8, 0, 8, 4),
            Padding = new Thickness(6),
            Child = composerRow
        };

        _status = new TextBlock
        {
            Text = "Enter to send · Shift+Enter for a new line",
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
            Focusable = false
        };
        _jump.Click += (_, _) => ScrollToEnd();

        var statusRow = new Grid { Margin = new Thickness(10, 0, 10, 6) };
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_status, 0);
        Grid.SetColumn(_jump, 1);
        statusRow.Children.Add(_status);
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

        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_transcript, 0);
        Grid.SetRow(_fileStrip, 1);
        Grid.SetRow(composerBorder, 2);
        Grid.SetRow(statusRow, 3);
        Children.Add(_transcript);
        Children.Add(_fileStrip);
        Children.Add(composerBorder);
        Children.Add(statusRow);

        _coalesceTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = CoalesceInterval
        };
        _coalesceTimer.Tick += (_, _) => OnCoalesceTick();

        _source.Changed += OnSourceChanged;
        _source.StatusChanged += OnSourceStatusChanged;
    }

    public FrameworkElement Visual => this;
    public event Action<string>? StatusChanged;

    internal IChatTranscriptSource Source => _source;
    internal ListBox Transcript => _transcript;
    internal TextBox Composer => _composer;
    internal Button SendButton => _send;
    internal Button StopButton => _stop;
    internal bool IsSendEnabled => _send.IsEnabled;

    /// <summary>The card working folder that changed-file paths are resolved against.</summary>
    internal string? WorkingFolder { get; set; }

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
            _attached = _source.IsAttached;
            RefreshNow();
        }
    }

    public void Disconnect()
    {
        if (_disposed) return;
        CancelPendingEdit();
        _attached = false;
        _source.Disconnect();
        UpdateInputState();
    }

    public void Clear()
    {
        if (_disposed) return;
        CancelPendingEdit();
        _source.Clear();
        RefreshNow();
    }

    /// <summary>Chat reflows in WPF; the remote PTY is never resized.</summary>
    public void SetHostResizing(bool resizing) { }

    internal bool HandleComposerKey(Key key, ModifierKeys modifiers)
    {
        if (key != Key.Enter || (modifiers & ModifierKeys.Shift) != 0) return false;
        _ = SendAsync();
        return true;
    }

    private void OnComposerPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleComposerKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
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
        UpdateInputState();
        try
        {
            if (_pendingEditId is { } editId)
            {
                _pendingEditId = null;
                _source.Engine.TruncateFrom(editId);
            }
            await _source.SendAsync(text, _lifetime.Token);
            if (!_disposed && clearComposer) _composer.Text = "";
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            _source.Engine.AppendSystem(ex.Message);
            Status(ex.Message);
        }
        finally
        {
            _sending = false;
            if (!_disposed) UpdateInputState();
        }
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
        _composer.IsEnabled = _attached;
        _send.IsEnabled = interactive && !_sending;
        _stop.IsEnabled = interactive;
        UpdateLiveActions();
    }

    private void OnSourceChanged()
    {
        _attached = _source.IsAttached;
        if (Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        try
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)(() =>
            {
                Interlocked.Exchange(ref _refreshQueued, 0);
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
                if (delta.Entry is not { } removed || !_itemIndex.TryGetValue(removed.Id, out int at)) continue;
                if (_pendingEditId == removed.Id) CancelPendingEdit();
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
        if (string.IsNullOrWhiteSpace(WorkingFolder))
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
        if (string.IsNullOrWhiteSpace(WorkingFolder) || string.IsNullOrWhiteSpace(relative)) return null;
        string trimmed = relative.Replace('\\', '/').Trim();
        if (trimmed.Length == 0 || Path.IsPathRooted(trimmed)) return null;
        foreach (var segment in trimmed.Split('/'))
        {
            if (segment == "..") return null;
        }

        string root = Path.GetFullPath(WorkingFolder);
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
        // One pane timer covers streaming text and the live duration of a running tool step.
        bool streaming = _items.Any(item => item.Streaming || item.ToolState == ChatToolStepState.Running);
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
        _disposed = true;
        _source.Changed -= OnSourceChanged;
        _source.StatusChanged -= OnSourceStatusChanged;
        _composer.PreviewKeyDown -= OnComposerPreviewKeyDown;
        _composer.RemoveHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler(OnComposerTextChanged));
        try { _lifetime.Cancel(); } catch (ObjectDisposedException) { }
        _coalesceTimer?.Stop();
        _coalesceTimer = null;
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

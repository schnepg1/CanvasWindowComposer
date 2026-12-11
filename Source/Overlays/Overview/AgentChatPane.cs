using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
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
    private DispatcherTimer? _coalesceTimer;
    private int _refreshQueued;
    private bool _attached;
    private bool _observing;
    private bool _sending;
    private bool _stickToBottom = true;
    private bool _disposed;
    private double _fontSize = AgentCardScale.TerminalFontSize;

    public AgentChatPane(IAgentSessionManager herdr, Guid cardId, AgentProfile profile,
        IChatTranscriptSource? customSource = null)
    {
        _cardId = cardId;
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

        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_transcript, 0);
        Grid.SetRow(composerBorder, 1);
        Grid.SetRow(statusRow, 2);
        Children.Add(_transcript);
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

    public double FontSize
    {
        get => _fontSize;
        set
        {
            _fontSize = Math.Clamp(value, AgentCardScale.MinimumTerminalFontSize,
                AgentCardScale.MaximumTerminalFontSize);
            _transcript.FontSize = _fontSize;
            _composer.FontSize = Math.Max(12, _fontSize - 1);
            _status.FontSize = Math.Max(10, _fontSize - 3);
        }
    }

    public async Task Attach(bool observe)
    {
        if (_disposed) return;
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
        _attached = false;
        _source.Disconnect();
        UpdateInputState();
    }

    public void Clear()
    {
        if (_disposed) return;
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
    {
        if (_disposed || _sending || !_attached || _observing) return;
        string text = _composer.Text;
        if (string.IsNullOrWhiteSpace(text)) return;

        _sending = true;
        UpdateInputState();
        try
        {
            await _source.SendAsync(text, _lifetime.Token);
            if (!_disposed) _composer.Text = "";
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
    }

    private void RefreshNow()
    {
        if (_disposed) return;
        bool added = false;
        foreach (var delta in _source.Engine.DrainDeltas())
        {
            if (delta.Kind == ChatTranscriptChangeKind.Reset)
            {
                _items.Clear();
                _itemIndex.Clear();
                added = true;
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
        if (added) ScrollToEndIfSticky();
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
        bool streaming = _items.Any(item => item.Streaming);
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

    private static DataTemplate BuildItemTemplate()
    {
        var factory = new FrameworkElementFactory(typeof(ChatEntryView));
        factory.SetBinding(ChatEntryView.EntryProperty, new System.Windows.Data.Binding());
        return new DataTemplate { VisualTree = factory };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _source.Changed -= OnSourceChanged;
        _source.StatusChanged -= OnSourceStatusChanged;
        _composer.PreviewKeyDown -= OnComposerPreviewKeyDown;
        try { _lifetime.Cancel(); } catch (ObjectDisposedException) { }
        _coalesceTimer?.Stop();
        _coalesceTimer = null;
        _source.Dispose();
        _transcript.ItemsSource = null;
        _items.Clear();
        _itemIndex.Clear();
        _lifetime.Dispose();
    }
}

/// <summary>Renders one transcript entry into Fluent text/code blocks.</summary>
internal sealed class ChatEntryView : Border
{
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    public static readonly DependencyProperty EntryProperty = DependencyProperty.Register(
        nameof(Entry), typeof(ChatEntry), typeof(ChatEntryView),
        new PropertyMetadata(null, (dependencyObject, args) =>
        {
            var oldEntry = (ChatEntry?)args.OldValue;
            var newEntry = (ChatEntry?)args.NewValue;
            if (oldEntry is not null && newEntry is not null
                && oldEntry.Text == newEntry.Text && oldEntry.Role == newEntry.Role
                && oldEntry.Delivery == newEntry.Delivery && oldEntry.Streaming == newEntry.Streaming
                && oldEntry.Truncated == newEntry.Truncated) return;
            ((ChatEntryView)dependencyObject).Rebuild(newEntry);
        }));

    public ChatEntryView()
    {
        Margin = new Thickness(0, 0, 0, 8);
        CornerRadius = new CornerRadius(6);
        Padding = new Thickness(10, 7, 10, 7);
        BorderThickness = new Thickness(1);
    }

    public ChatEntry? Entry
    {
        get => (ChatEntry?)GetValue(EntryProperty);
        set => SetValue(EntryProperty, value);
    }

    private void Rebuild(ChatEntry? entry)
    {
        if (entry is null)
        {
            Child = null;
            return;
        }

        var (background, border, foreground) = Palette(entry.Role);
        Background = background;
        BorderBrush = border;

        var panel = new StackPanel();
        string? label = RoleLabel(entry);
        if (!string.IsNullOrEmpty(label))
        {
            panel.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = foreground,
                Margin = new Thickness(0, 0, 0, 4),
                Opacity = 0.75
            });
        }

        foreach (var block in ChatMarkdown.Parse(entry.Text))
        {
            if (block.Kind == ChatBlockKind.Code)
            {
                var code = new TextBlock
                {
                    Text = block.Text,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = MissionControlTheme.TextSecondary
                };
                panel.Children.Add(new Border
                {
                    Background = Frozen("#0B1120"),
                    BorderBrush = MissionControlTheme.CardBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(8),
                    Margin = new Thickness(0, 4, 0, 4),
                    Child = code
                });
            }
            else
            {
                var text = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = foreground
                };
                if (block.Inlines is { Count: > 0 } inlines)
                {
                    foreach (var span in inlines)
                    {
                        text.Inlines.Add(span.IsCode
                            ? new Run(span.Text) { FontFamily = MonoFont, Foreground = MissionControlTheme.AccentBlue }
                            : new Run(span.Text));
                    }
                }
                else
                {
                    text.Text = block.Text;
                }
                panel.Children.Add(text);
            }
        }

        if (entry.Streaming)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "…",
                Foreground = MissionControlTheme.TextMuted,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }
        if (entry.Truncated)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Output truncated",
                FontSize = 11,
                Foreground = MissionControlTheme.TextMuted,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        Child = panel;
    }

    private static string? RoleLabel(ChatEntry entry) => entry.Role switch
    {
        ChatRole.User => entry.Delivery == ChatDelivery.Pending ? "You · sending…" : "You",
        ChatRole.Tool => "Tool",
        ChatRole.System => "System",
        ChatRole.History => "History",
        _ => null
    };

    private static (Brush Background, Brush Border, Brush Foreground) Palette(ChatRole role) => role switch
    {
        ChatRole.User => (Frozen("#1E3A8A"), Frozen("#3B82F6"), MissionControlTheme.TextPrimary),
        ChatRole.Tool => (Frozen("#111827"), Frozen("#334155"), MissionControlTheme.TextSecondary),
        ChatRole.System => (Frozen("#3A2A0A"), Frozen("#A16207"), Frozen("#FDE68A")),
        ChatRole.History => (Frozen("#0F172A"), Frozen("#1E293B"), MissionControlTheme.TextMuted),
        _ => (Frozen("#0F172A"), Frozen("#1E293B"), MissionControlTheme.TextPrimary)
    };

    private static SolidColorBrush Frozen(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}

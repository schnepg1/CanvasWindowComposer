using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CanvasDesktop.Ai;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using RichTextBox = System.Windows.Controls.RichTextBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Renders one transcript entry. Text is hosted in read-only <see cref="RichTextBox"/>
/// blocks, so the output can be selected with the mouse or keyboard and copied with
/// Ctrl+C. The view caches the entry's parsed Markdown snapshot and only creates visuals
/// for blocks that changed, so a streaming delta does not rebuild closed blocks.
/// </summary>
internal sealed class AgentChatEntryView : Border
{
    internal static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");
    private static readonly TimeSpan CopiedLabelDuration = TimeSpan.FromSeconds(1.2);

    public static readonly DependencyProperty EntryProperty = DependencyProperty.Register(
        nameof(Entry), typeof(ChatEntry), typeof(AgentChatEntryView),
        new PropertyMetadata(null, (dependencyObject, args) =>
            ((AgentChatEntryView)dependencyObject).Render((ChatEntry?)args.NewValue)));

    private readonly StackPanel _blockHost = new();
    private readonly List<ChatBlock> _rendered = [];
    private readonly List<UIElement> _visuals = [];
    private readonly Button _copyButton;
    private ChatMarkdownSnapshot? _snapshot;
    private Guid _entryId;
    private DispatcherTimer? _copiedResetTimer;

    public AgentChatEntryView()
    {
        Margin = new Thickness(0, 0, 0, 8);
        CornerRadius = new CornerRadius(6);
        Padding = new Thickness(10, 7, 10, 7);
        BorderThickness = new Thickness(1);

        _copyButton = CreateActionButton("Copy");
        _copyButton.Click += (_, _) => CopyMessageText();
        Unloaded += (_, _) => StopCopiedTimer();
    }

    public ChatEntry? Entry
    {
        get => (ChatEntry?)GetValue(EntryProperty);
        set => SetValue(EntryProperty, value);
    }

    /// <summary>The last parsed snapshot, exposed for tests.</summary>
    internal ChatMarkdownSnapshot? Snapshot => _snapshot;

    /// <summary>How many block visuals the last render created.</summary>
    internal int RebuiltBlockVisuals { get; private set; }

    /// <summary>The block visuals in display order, exposed for tests.</summary>
    internal IReadOnlyList<UIElement> BlockVisuals => _visuals;

    internal Button CopyButton => _copyButton;

    /// <summary>How this row is laid out; set from the entry role.</summary>
    internal ChatRowLayout Layout { get; private set; }

    /// <summary>The plain text the message Copy action writes.</summary>
    internal string MessageCopyPayload =>
        ChatMarkdown.ToPlainText(_snapshot?.Blocks) is { Length: > 0 } text ? text : Entry?.Text ?? "";

    /// <summary>The raw code of every code block, in display order.</summary>
    internal IReadOnlyList<string> CodeBlocks => _snapshot is null
        ? []
        : _snapshot.Blocks.Where(block => block.Kind == ChatBlockKind.Code)
            .Select(block => block.Text).ToArray();

    /// <summary>Clipboard writer, replaceable so tests can simulate a locked clipboard.</summary>
    internal Func<string, bool> ClipboardWriter { get; set; } = WriteClipboard;

    internal bool CopyMessageText() => WriteText(MessageCopyPayload, _copyButton);

    internal bool CopyCodeText(int codeBlockIndex)
    {
        if (codeBlockIndex < 0) return false;
        int seen = -1;
        for (int index = 0; index < _rendered.Count && index < _visuals.Count; index++)
        {
            if (_rendered[index].Kind != ChatBlockKind.Code) continue;
            seen++;
            if (seen != codeBlockIndex) continue;
            return WriteText(_rendered[index].Text, CodeCopyButton(_visuals[index]));
        }
        return false;
    }

    private bool WriteText(string text, Button feedback)
    {
        if (string.IsNullOrEmpty(text)) return false;
        bool copied;
        try
        {
            copied = ClipboardWriter(text);
        }
        catch (Exception)
        {
            // A locked clipboard is normal on Windows and must never escape the UI event.
            copied = false;
        }
        if (copied) ShowCopied(feedback);
        return copied;
    }

    private static bool WriteClipboard(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException
            or ThreadStateException)
        {
            return false;
        }
    }

    private void ShowCopied(Button button)
    {
        button.Content = "Copied";
        if (_copiedResetTimer is null)
        {
            _copiedResetTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = CopiedLabelDuration
            };
            _copiedResetTimer.Tick += (_, _) =>
            {
                StopCopiedTimer();
                ResetCopiedLabel(_copyButton);
                foreach (var visual in _visuals)
                {
                    var codeCopy = CodeCopyButton(visual);
                    if (codeCopy is not null) ResetCopiedLabel(codeCopy);
                }
            };
        }
        _copiedResetTimer.Stop();
        _copiedResetTimer.Start();
    }

    private static void ResetCopiedLabel(Button button)
    {
        if (button.Content is "Copied") button.Content = "Copy";
    }

    private void StopCopiedTimer()
    {
        _copiedResetTimer?.Stop();
        _copiedResetTimer = null;
    }

    private void Render(ChatEntry? entry)
    {
        if (entry is null)
        {
            _snapshot = null;
            _rendered.Clear();
            _visuals.Clear();
            _blockHost.Children.Clear();
            Child = null;
            return;
        }

        if (_entryId != entry.Id)
        {
            _entryId = entry.Id;
            _snapshot = null;
            _rendered.Clear();
            _visuals.Clear();
            _blockHost.Children.Clear();
        }

        // The reusable children move to a fresh panel on every render, so detach them first.
        if (_blockHost.Parent is Panel blockParent) blockParent.Children.Remove(_blockHost);
        if (_copyButton.Parent is Panel copyParent) copyParent.Children.Remove(_copyButton);

        Layout = LayoutFor(entry.Role);
        _snapshot = ChatIncrementalMarkdown.Parse(_snapshot, entry.Text);
        SyncBlocks(_snapshot.Blocks, entry.Role);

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
        panel.Children.Add(_blockHost);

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

        panel.Children.Add(BuildActionRow(entry));

        Child = panel;
    }

    private FrameworkElement BuildActionRow(ChatEntry entry)
    {
        _copyButton.Content = "Copy";
        _copyButton.Visibility = entry.Role == ChatRole.System ? Visibility.Collapsed : Visibility.Visible;
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 0)
        };
        row.Children.Add(_copyButton);
        return row;
    }

    /// <summary>
    /// Keeps every visual whose block is the same instance as before and rebuilds only the
    /// blocks the incremental parse produced.
    /// </summary>
    private void SyncBlocks(IReadOnlyList<ChatBlock> blocks, ChatRole role)
    {
        int reuse = 0;
        while (reuse < _rendered.Count && reuse < blocks.Count
            && ReferenceEquals(_rendered[reuse], blocks[reuse])) reuse++;
        RebuiltBlockVisuals = 0;
        for (int index = _rendered.Count - 1; index >= reuse; index--)
        {
            _blockHost.Children.RemoveAt(index);
            _rendered.RemoveAt(index);
            _visuals.RemoveAt(index);
        }
        for (int index = reuse; index < blocks.Count; index++)
        {
            var visual = CreateBlockVisual(blocks[index], role);
            _blockHost.Children.Add(visual);
            _rendered.Add(blocks[index]);
            _visuals.Add(visual);
            RebuiltBlockVisuals++;
        }
    }

    private FrameworkElement CreateBlockVisual(ChatBlock block, ChatRole role)
    {
        if (block.Kind == ChatBlockKind.Code)
        {
            var code = CreateSelectableHost([new ChatInlineSpan(block.Text, false)], MonoFont,
                MissionControlTheme.TextSecondary);
            return BuildCodeBlock(block, code);
        }

        var inlines = block.Inlines is { Count: > 0 } spans
            ? spans
            : [new ChatInlineSpan(block.Text, false)];
        return CreateSelectableHost(inlines, null,
            role == ChatRole.History ? MissionControlTheme.TextMuted : MissionControlTheme.TextSecondary);
    }

    private FrameworkElement BuildCodeBlock(ChatBlock block, RichTextBox code)
    {
        var copy = CreateActionButton("Copy", 10);
        copy.HorizontalAlignment = HorizontalAlignment.Right;
        copy.VerticalAlignment = VerticalAlignment.Top;
        copy.Margin = new Thickness(0, 2, 2, 0);
        copy.Click += (_, _) => WriteText(block.Text, copy);
        copy.Name = "CodeCopy";

        var host = new Grid();
        host.Children.Add(code);
        host.Children.Add(copy);
        return new Border
        {
            Background = MissionControlTheme.BannerBackground,
            BorderBrush = MissionControlTheme.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 4, 0, 4),
            Child = host
        };
    }

    private static Button? CodeCopyButton(UIElement visual) =>
        visual is Border { Child: Grid grid } ? grid.Children.OfType<Button>().FirstOrDefault() : null;

    private static RichTextBox CreateSelectableHost(IReadOnlyList<ChatInlineSpan> inlines,
        FontFamily? font, Brush foreground)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        foreach (var span in inlines)
        {
            paragraph.Inlines.Add(span.IsCode
                ? new Run(span.Text) { FontFamily = MonoFont, Foreground = MissionControlTheme.AccentBlue }
                : new Run(span.Text));
        }

        var document = new FlowDocument(paragraph)
        {
            PagePadding = new Thickness(0),
            Foreground = foreground,
            TextAlignment = TextAlignment.Left
        };
        if (font is not null) document.FontFamily = font;

        var host = new RichTextBox
        {
            Document = document,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
            IsUndoEnabled = false,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 4),
            Foreground = foreground,
            CaretBrush = MissionControlTheme.TextPrimary,
            SelectionBrush = MissionControlTheme.AccentBlue,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            IsTabStop = false
        };
        SpellCheck.SetIsEnabled(host, false);
        host.PreviewMouseWheel += ForwardMouseWheel;
        return host;
    }

    /// <summary>Lets the transcript scroll while the pointer is over a text host.</summary>
    private static void ForwardMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not DependencyObject source) return;
        DependencyObject? parent = VisualTreeHelper.GetParent(source);
        while (parent is not null and not ScrollViewer) parent = VisualTreeHelper.GetParent(parent);
        if (parent is not ScrollViewer viewer) return;
        viewer.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
        {
            RoutedEvent = UIElement.MouseWheelEvent,
            Source = source
        });
        e.Handled = true;
    }

    private static Button CreateActionButton(string text, double fontSize = 11) => new()
    {
        Content = text,
        Appearance = ControlAppearance.Secondary,
        FontSize = fontSize,
        Padding = new Thickness(6, 1, 6, 1),
        MinWidth = 0,
        Focusable = true
    };

    private static ChatRowLayout LayoutFor(ChatRole role) => role switch
    {
        ChatRole.User => ChatRowLayout.User,
        ChatRole.Assistant or ChatRole.History => ChatRowLayout.Assistant,
        _ => ChatRowLayout.Tool
    };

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

/// <summary>The three transcript row shapes.</summary>
internal enum ChatRowLayout
{
    User,
    Assistant,
    Tool
}

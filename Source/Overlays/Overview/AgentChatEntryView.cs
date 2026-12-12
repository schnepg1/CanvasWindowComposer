using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using CanvasDesktop.Ai;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Renders one transcript entry. The view caches the entry's parsed Markdown snapshot and
/// only creates visuals for blocks that changed, so a streaming delta does not rebuild
/// the blocks that were already on screen.
/// </summary>
internal sealed class AgentChatEntryView : Border
{
    internal static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");

    public static readonly DependencyProperty EntryProperty = DependencyProperty.Register(
        nameof(Entry), typeof(ChatEntry), typeof(AgentChatEntryView),
        new PropertyMetadata(null, (dependencyObject, args) =>
            ((AgentChatEntryView)dependencyObject).Render((ChatEntry?)args.NewValue)));

    private readonly StackPanel _blockHost = new();
    private readonly List<ChatBlock> _rendered = [];
    private ChatMarkdownSnapshot? _snapshot;
    private Guid _entryId;

    public AgentChatEntryView()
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

    /// <summary>The last parsed snapshot, exposed for tests.</summary>
    internal ChatMarkdownSnapshot? Snapshot => _snapshot;

    /// <summary>How many block visuals the last render created.</summary>
    internal int RebuiltBlockVisuals { get; private set; }

    private void Render(ChatEntry? entry)
    {
        if (entry is null)
        {
            _snapshot = null;
            _rendered.Clear();
            _blockHost.Children.Clear();
            Child = null;
            return;
        }

        if (_entryId != entry.Id)
        {
            _entryId = entry.Id;
            _snapshot = null;
            _rendered.Clear();
            _blockHost.Children.Clear();
        }

        _snapshot = ChatIncrementalMarkdown.Parse(_snapshot, entry.Text);
        SyncBlocks(_snapshot.Blocks);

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

        Child = panel;
    }

    /// <summary>
    /// Keeps every visual whose block is the same instance as before and rebuilds only the
    /// blocks the incremental parse produced.
    /// </summary>
    private void SyncBlocks(IReadOnlyList<ChatBlock> blocks)
    {
        int reuse = 0;
        while (reuse < _rendered.Count && reuse < blocks.Count
            && ReferenceEquals(_rendered[reuse], blocks[reuse])) reuse++;
        RebuiltBlockVisuals = 0;
        for (int index = _rendered.Count - 1; index >= reuse; index--)
        {
            _blockHost.Children.RemoveAt(index);
            _rendered.RemoveAt(index);
        }
        for (int index = reuse; index < blocks.Count; index++)
        {
            _blockHost.Children.Add(CreateBlockVisual(blocks[index]));
            _rendered.Add(blocks[index]);
            RebuiltBlockVisuals++;
        }
    }

    private static FrameworkElement CreateBlockVisual(ChatBlock block)
    {
        if (block.Kind == ChatBlockKind.Code)
        {
            var code = new TextBlock
            {
                Text = block.Text,
                FontFamily = MonoFont,
                TextWrapping = TextWrapping.Wrap,
                Foreground = MissionControlTheme.TextSecondary
            };
            return new Border
            {
                Background = Frozen("#0B1120"),
                BorderBrush = MissionControlTheme.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 4, 0, 4),
                Child = code
            };
        }

        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Foreground = MissionControlTheme.TextSecondary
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
        return text;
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

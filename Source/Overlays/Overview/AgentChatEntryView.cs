using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using CanvasDesktop.Ai;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using RichTextBox = System.Windows.Controls.RichTextBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Renders one transcript entry as a chat row: the user prompt is a narrow, right-aligned
/// bubble, assistant output is full width without any border, and tool or system work is a
/// thin single line. Text is hosted in read-only <see cref="RichTextBox"/> blocks, so output
/// can be selected and copied with Ctrl+C. The view caches the entry's parsed Markdown
/// snapshot and only creates visuals for blocks that changed.
/// </summary>
internal sealed class AgentChatEntryView : Grid
{
    internal static readonly FontFamily ProseFont = new("Segoe UI");
    internal static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Courier New");
    private static readonly TimeSpan CopiedLabelDuration = TimeSpan.FromSeconds(1.2);

    public static readonly DependencyProperty EntryProperty = DependencyProperty.Register(
        nameof(Entry), typeof(ChatEntry), typeof(AgentChatEntryView),
        new PropertyMetadata(null, (dependencyObject, args) =>
            ((AgentChatEntryView)dependencyObject).Render((ChatEntry?)args.NewValue)));

    private readonly StackPanel _root = new();
    private readonly StackPanel _blockHost = new();
    private readonly StackPanel _approvalHost = new();
    private readonly StackPanel _stepHost = new();
    private readonly StackPanel _tail = new();
    private readonly StackPanel _actionRow = new();
    private readonly StackPanel _lineRow = new();
    private readonly TextBlock _lineGlyph;
    private readonly TextBlock _lineText;
    private readonly TextBlock _stepDuration;
    private readonly Button _stepToggle;
    private readonly TextBlock _streamingMark;
    private readonly TextBlock _truncatedMark;
    private readonly TextBlock _supersededMark;
    private readonly TextBlock _turnFooter;
    private readonly Button _copyButton;
    private readonly Button _retryButton;
    private readonly Button _editButton;
    private readonly Button _forkButton;
    private readonly List<ChatBlock> _rendered = [];
    private readonly List<UIElement> _visuals = [];
    private Border? _bubble;
    private Border? _approval;
    private RichTextBox? _stepOutput;
    private ChatMarkdownSnapshot? _snapshot;
    private Guid _entryId;
    private ChatRowLayout? _chromeLayout;
    private double _lastRowWidth;
    private bool _toolExpanded;
    private ChatToolStepState _toolState = ChatToolStepState.None;
    private DateTimeOffset? _toolStartedAt;
    private bool _actionsEnabled = true;
    private bool _forkVisible = true;
    private DispatcherTimer? _copiedResetTimer;

    private const string ChatButtonStyles = """
        <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                            xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                            xmlns:ui="http://schemas.lepo.co/wpfui/2022/xaml">
          <Style x:Key="ChatButton" TargetType="{x:Type ui:Button}">
            <Setter Property="Background" Value="Transparent"/>
            <Setter Property="Foreground" Value="#CBDDF6"/>
            <Setter Property="BorderBrush" Value="Transparent"/>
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

    public AgentChatEntryView()
    {
        TextElement.SetFontFamily(this, ProseFont);
        Margin = new Thickness(0, 0, 0, 4);
        HorizontalAlignment = HorizontalAlignment.Stretch;
        Children.Add(_root);

        Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(ChatButtonStyles));

        _lineGlyph = new TextBlock
        {
            Text = "●",
            FontSize = 10,
            Foreground = MissionControlTheme.TextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 6, 0)
        };
        _lineText = new TextBlock
        {
            FontSize = 11,
            Foreground = MissionControlTheme.TextMuted,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        _lineRow.Orientation = Orientation.Horizontal;
        _lineRow.Margin = new Thickness(2, 1, 2, 1);
        _lineRow.Children.Add(_lineGlyph);
        _lineRow.Children.Add(_lineText);

        _stepDuration = new TextBlock
        {
            FontSize = 10,
            Foreground = MissionControlTheme.TextMuted,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0)
        };
        _stepToggle = CreateActionButton("Output", 10);
        _stepToggle.Padding = new Thickness(6, 0, 6, 0);
        _stepToggle.Margin = new Thickness(6, 0, 0, 0);
        _stepToggle.VerticalAlignment = VerticalAlignment.Center;
        _stepToggle.ToolTip = "Show the full tool output";
        _stepToggle.Click += (_, _) => ToggleStep();
        _lineRow.Children.Add(_stepDuration);
        _lineRow.Children.Add(_stepToggle);
        _stepHost.Margin = new Thickness(18, 0, 4, 2);
        _approvalHost.Margin = new Thickness(0, 0, 0, 6);

        _streamingMark = new TextBlock
        {
            Text = "…",
            Foreground = MissionControlTheme.TextMuted,
            Margin = new Thickness(0, 2, 0, 0)
        };
        _truncatedMark = new TextBlock
        {
            Text = "Output truncated",
            FontSize = 11,
            Foreground = MissionControlTheme.TextMuted,
            Margin = new Thickness(0, 4, 0, 0)
        };
        _supersededMark = new TextBlock
        {
            Text = "Superseded by a retry",
            FontSize = 11,
            FontStyle = FontStyles.Italic,
            Foreground = MissionControlTheme.TextMuted,
            Margin = new Thickness(0, 4, 0, 0),
            Visibility = Visibility.Collapsed
        };
        _turnFooter = new TextBlock
        {
            FontSize = 10,
            Foreground = MissionControlTheme.TextMuted,
            Margin = new Thickness(0, 4, 0, 0),
            Visibility = Visibility.Collapsed
        };
        _tail.Children.Add(_streamingMark);
        _tail.Children.Add(_truncatedMark);
        _tail.Children.Add(_supersededMark);
        _tail.Children.Add(_turnFooter);

        _copyButton = CreateActionButton("Copy");
        _copyButton.Style = (Style)FindResource("ChatButton");
        _copyButton.Click += (_, _) => CopyMessageText();
        _copyButton.HorizontalAlignment = HorizontalAlignment.Left;
        _retryButton = CreateActionButton("Retry");
        _retryButton.Style = (Style)FindResource("ChatButton");
        _retryButton.ToolTip = "Send the preceding prompt again";
        _retryButton.Click += (_, _) => RetryRequested?.Invoke(this, EventArgs.Empty);
        _editButton = CreateActionButton("Edit");
        _editButton.Style = (Style)FindResource("ChatButton");
        _editButton.ToolTip = "Load this prompt back into the composer";
        _editButton.Click += (_, _) => EditRequested?.Invoke(this, EventArgs.Empty);
        _forkButton = CreateActionButton("Fork");
        _forkButton.Style = (Style)FindResource("ChatButton");
        _forkButton.ToolTip = "Start a new agent card from this transcript";
        _forkButton.Click += (_, _) => ForkRequested?.Invoke(this, EventArgs.Empty);
        _actionRow.Orientation = Orientation.Horizontal;
        _actionRow.Margin = new Thickness(0, 2, 0, 0);
        _actionRow.Children.Add(_copyButton);
        _actionRow.Children.Add(_retryButton);
        _actionRow.Children.Add(_editButton);
        _actionRow.Children.Add(_forkButton);

        _root.Orientation = Orientation.Vertical;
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

    internal Button RetryButton => _retryButton;

    internal Button EditButton => _editButton;

    internal Button ForkButton => _forkButton;

    /// <summary>The width the visible action row needs, exposed for the bubble geometry test.</summary>
    internal double ActionRowWidth => MeasureActionRowWidth();

    /// <summary>Raised by the Retry action; the pane owns the send path.</summary>
    internal event EventHandler? RetryRequested;

    /// <summary>Raised by the Edit action; the pane owns the composer.</summary>
    internal event EventHandler? EditRequested;

    /// <summary>Raised by the Fork action; the pane owns the new-card path.</summary>
    internal event EventHandler? ForkRequested;

    /// <summary>
    /// False while a turn is streaming or a send is in flight: only Copy stays available then.
    /// </summary>
    internal bool ActionsEnabled
    {
        get => _actionsEnabled;
        set
        {
            if (_actionsEnabled == value) return;
            _actionsEnabled = value;
            UpdateActionAvailability();
        }
    }

    /// <summary>False when the host cannot create a forked card, so no dead button is shown.</summary>
    internal bool ForkVisible
    {
        get => _forkVisible;
        set
        {
            if (_forkVisible == value) return;
            _forkVisible = value;
            UpdateActionAvailability();
        }
    }

    /// <summary>The collapsed label of a tool step, or null.</summary>
    internal string? ToolStepLabel => _chromeLayout == ChatRowLayout.Tool ? _lineText.Text : null;

    /// <summary>The duration text of a tool step, or null for a system row.</summary>
    internal string? ToolStepDuration => _stepDuration.Visibility == Visibility.Visible ? _stepDuration.Text : null;

    internal ChatToolStepState ToolState => _toolState;

    internal bool ToolExpanded => _toolExpanded;

    internal Button ToolToggle => _stepToggle;

    /// <summary>The expanded tool output host, or null while collapsed.</summary>
    internal RichTextBox? ToolOutput => _stepOutput;

    /// <summary>The finished-turn line under an answer, or empty when the turn has no timing.</summary>
    internal string FooterText => _turnFooter.Text;

    /// <summary>The display-only approval card, or null when the entry is not an unconfirmed send.</summary>
    internal Border? ApprovalCard => _approval;

    /// <summary>The user bubble, or null for the borderless assistant and tool shapes.</summary>
    internal Border? Bubble => _bubble;

    /// <summary>The thin single line a tool or system row shows, or null.</summary>
    internal TextBlock? LineSummary => _chromeLayout == ChatRowLayout.Tool ? _lineText : null;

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
            // The copy button always exists for a code visual; fall back to the message
            // button so the label feedback never needs a null check.
            return WriteText(_rendered[index].Text, CodeCopyButton(_visuals[index]) ?? _copyButton);
        }
        return false;
    }

    private void Render(ChatEntry? entry)
    {
        if (entry is null)
        {
            Reset();
            return;
        }

        if (_entryId != entry.Id)
        {
            _entryId = entry.Id;
            Reset();
        }

        var layout = LayoutFor(entry.Role);
        Layout = layout;
        if (_chromeLayout != layout) BuildChrome(layout);

        _snapshot = ChatIncrementalMarkdown.Parse(_snapshot, entry.Text);
        if (layout == ChatRowLayout.Tool)
        {
            if (entry.Role == ChatRole.System) SyncLine(entry);
            else SyncToolStep(entry);
        }
        else
        {
            SyncBlocks(_snapshot.Blocks, entry.Role);
        }
        SyncApproval(entry);

        _streamingMark.Visibility = entry.Streaming ? Visibility.Visible : Visibility.Collapsed;
        _truncatedMark.Visibility = entry.Truncated ? Visibility.Visible : Visibility.Collapsed;
        _supersededMark.Visibility = entry.Superseded ? Visibility.Visible : Visibility.Collapsed;
        // The turn duration footer belongs to a finished answer, never to a tool step.
        bool turnRow = entry.Role is ChatRole.Assistant or ChatRole.History;
        _turnFooter.Text = turnRow && entry.Duration is { } turn
            ? "Answered in " + AgentChatLayout.FormatDuration(turn)
            : "";
        _turnFooter.Visibility = _turnFooter.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateActionAvailability();
        SizeBubble();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        SizeBubble();
    }

    /// <summary>
    /// Re-fits the prompt bubble after the chat font size changed. The text measurement uses
    /// the inherited font size, and the row width does not change with the font, so nothing
    /// would re-measure the bubble on its own.
    /// </summary>
    internal void RefreshFontMetrics() => SizeBubble();

    /// <summary>
    /// Sizes the prompt bubble to its text, capped at the readable fraction of the row. The
    /// text host reports the whole available width as its desired width, so the bubble needs
    /// an explicit width; otherwise a one-word prompt would still be a wide block.
    /// </summary>
    private void SizeBubble()
    {
        if (_bubble is null)
        {
            return;
        }

        double rowWidth = ActualWidth > 0 ? ActualWidth : _lastRowWidth;
        if (rowWidth <= 0)
        {
            _bubble.ClearValue(WidthProperty);
            return;
        }
        _lastRowWidth = rowWidth;

        double padding = _bubble.Padding.Left + _bubble.Padding.Right;
        double cap = Math.Max(AgentChatLayout.MinimumUserBubbleWidth, rowWidth * AgentChatLayout.UserBubbleWidthRatio) - padding;
        // The action row sits inside the bubble, so the bubble fits the wider of the prompt
        // text and its own buttons. Text alone gave a 60 px bubble around a 106 px row.
        double content = Math.Max(MeasurePromptWidth(cap), MeasureActionRowWidth());
        _bubble.Width = Math.Ceiling(Math.Min(rowWidth - padding, content)) + padding;
    }

    /// <summary>
    /// The width the visible action buttons need. Measured with an unbounded width so the row
    /// reports what it needs instead of what the current bubble width allows.
    /// </summary>
    private double MeasureActionRowWidth()
    {
        _actionRow.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _actionRow.DesiredSize.Width;
    }

    private double MeasurePromptWidth(double cap)
    {
        string text = MessageCopyPayload.TrimEnd('\n');
        if (text.Length == 0) return AgentChatLayout.MinimumUserBubbleWidth;
        double fontSize = TextElement.GetFontSize(this);
        if (fontSize <= 0) fontSize = 13;
        var typeface = new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal,
            FontWeights.Normal, FontStretches.Normal);
        var formatted = new FormattedText(text, System.Globalization.CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, typeface, fontSize, MissionControlTheme.TextPrimary,
            1.0)
        {
            MaxTextWidth = Math.Max(40, cap)
        };
        return Math.Max(40, Math.Min(cap, formatted.WidthIncludingTrailingWhitespace));
    }

    private void Reset()
    {
        _snapshot = null;
        _rendered.Clear();
        _visuals.Clear();
        _blockHost.Children.Clear();
        _approvalHost.Children.Clear();
        _stepHost.Children.Clear();
        _approval = null;
        _stepOutput = null;
        // Expansion belongs to one entry: a recycled row must never open a different step.
        _toolExpanded = false;
        _toolState = ChatToolStepState.None;
        _toolStartedAt = null;
        _chromeLayout = null;
        _bubble = null;
        _root.Children.Clear();
    }

    /// <summary>Builds the row shape for a role. Assistant output has no border at all.</summary>
    private void BuildChrome(ChatRowLayout layout)
    {
        Detach(_blockHost);
        Detach(_tail);
        Detach(_actionRow);
        Detach(_lineRow);
        _root.Children.Clear();
        _bubble = null;

        var body = new StackPanel { Orientation = Orientation.Vertical };
        if (layout == ChatRowLayout.Tool)
        {
            body.Children.Add(_lineRow);
            body.Children.Add(_stepHost);
        }
        else
        {
            body.Children.Add(_blockHost);
            body.Children.Add(_tail);
        }
        body.Children.Add(_actionRow);

        if (layout == ChatRowLayout.User)
        {
            _bubble = new Border
            {
                Background = MissionControlTheme.AvatarBackground,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 7, 10, 3),
                HorizontalAlignment = HorizontalAlignment.Right,
                Child = body
            };
            // The approval card is a full-width banner; the prompt bubble keeps its own width.
            _root.Children.Add(_approvalHost);
            _root.Children.Add(_bubble);
        }
        else
        {
            _root.Children.Add(body);
        }

        _actionRow.Margin = layout == ChatRowLayout.Tool
            ? new Thickness(8, 0, 0, 0)
            : new Thickness(0, 2, 0, 0);
        _chromeLayout = layout;
    }

    private static void Detach(FrameworkElement element)
    {
        if (element.Parent is Panel parent) parent.Children.Remove(element);
    }

    private void SyncLine(ChatEntry entry)
    {
        string line = FirstLine(entry.Text);
        bool system = entry.Role == ChatRole.System;
        _lineText.Text = line;
        _lineText.ToolTip = entry.Text;
        _lineGlyph.Text = system ? "!" : "●";
        _lineGlyph.Foreground = system ? MissionControlTheme.WarningText : MissionControlTheme.AccentBlue;
        _lineText.Foreground = system ? MissionControlTheme.WarningText : MissionControlTheme.TextMuted;
        ToolTip = system ? entry.Text : null;
        _toolState = ChatToolStepState.None;
        _stepDuration.Visibility = Visibility.Collapsed;
        _stepToggle.Visibility = Visibility.Collapsed;
        _stepHost.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// One tool step row: state glyph, label and duration when collapsed; the full output in a
    /// selectable host when expanded. A failed step keeps its glyph and colour while collapsed.
    /// </summary>
    private void SyncToolStep(ChatEntry entry)
    {
        _toolState = entry.ToolState;
        _toolStartedAt = entry.StartedAt;
        _lineText.Text = FirstLine(entry.Text);
        _lineText.ToolTip = entry.Text;

        bool failed = entry.ToolState == ChatToolStepState.Failed;
        bool running = entry.ToolState == ChatToolStepState.Running;
        bool cancelled = entry.ToolState == ChatToolStepState.Cancelled;
        _lineGlyph.Text = failed ? "\u2717" : cancelled ? "\u2298" : running ? "\u25D0" : "\u2713";
        _lineGlyph.Foreground = failed ? MissionControlTheme.WarningText
            : cancelled ? MissionControlTheme.TextMuted
            : MissionControlTheme.AccentBlue;
        _lineText.Foreground = failed ? MissionControlTheme.WarningText : MissionControlTheme.TextMuted;
        ToolTip = entry.Text;

        _stepDuration.Text = StepDurationText(entry, DateTimeOffset.UtcNow);
        _stepDuration.Visibility = Visibility.Visible;
        bool hasOutput = HasOutputBeyondLabel(entry.Text);
        _stepToggle.Visibility = hasOutput ? Visibility.Visible : Visibility.Collapsed;
        if (!hasOutput && _toolExpanded)
        {
            _toolExpanded = false;
            _stepHost.Children.Clear();
            _stepOutput = null;
        }
        _stepToggle.Content = _toolExpanded ? "Hide" : "Output";
        _stepHost.Visibility = _toolExpanded ? Visibility.Visible : Visibility.Collapsed;
        if (_toolExpanded) SyncStepOutput(entry.Text);
    }

    private void ToggleStep()
    {
        if (Entry is not { } entry) return;
        _toolExpanded = !_toolExpanded;
        _stepToggle.Content = _toolExpanded ? "Hide" : "Output";
        _stepToggle.ToolTip = _toolExpanded ? "Hide the tool output" : "Show the full tool output";
        _stepHost.Visibility = _toolExpanded ? Visibility.Visible : Visibility.Collapsed;
        if (_toolExpanded) SyncStepOutput(entry.Text);
        else
        {
            _stepHost.Children.Clear();
            _stepOutput = null;
        }
    }

    private void SyncStepOutput(string text)
    {
        if (_stepOutput is null)
        {
            _stepOutput = CreateTextHost(new FlowDocument(new Paragraph { Margin = new Thickness(0) }),
                MissionControlTheme.TextSecondary, mono: true);
            _stepOutput.FontSize = Math.Max(10, TextElement.GetFontSize(this) - 2);
            _stepHost.Children.Add(_stepOutput);
        }
        // A delta on the same entry keeps the fold-out open and refreshes its text.
        if (_stepOutput.Document.Blocks.FirstBlock is Paragraph paragraph)
        {
            paragraph.Inlines.Clear();
            paragraph.Inlines.Add(new Run(text));
        }
    }

    /// <summary>
    /// Shows the live duration of a running step. The pane calls this from its single coalesce
    /// timer, so no step owns a timer of its own.
    /// </summary>
    internal void RefreshElapsed(DateTimeOffset now)
    {
        if (_toolState != ChatToolStepState.Running || Entry is not { } entry) return;
        _stepDuration.Text = StepDurationText(entry, now);
    }

    private static string StepDurationText(ChatEntry entry, DateTimeOffset now)
    {
        if (entry.ToolState == ChatToolStepState.Running)
        {
            var elapsed = entry.StartedAt is { } started && now >= started ? now - started : TimeSpan.Zero;
            return "Running " + FormatDuration(elapsed);
        }
        if (entry.ToolState == ChatToolStepState.Failed)
            return "Failed" + (entry.Duration is { } failed ? " \u00B7 " + FormatDuration(failed) : "");
        if (entry.ToolState == ChatToolStepState.Cancelled)
            return "Cancelled" + (entry.Duration is { } cancelled ? " \u00B7 " + FormatDuration(cancelled) : "");
        return entry.Duration is { } duration ? FormatDuration(duration) : "";
    }

    private static string FormatDuration(TimeSpan duration) => AgentChatLayout.FormatDuration(duration);

    private static bool HasOutputBeyondLabel(string text)
    {
        if (text.Contains('\n')) return true;
        return FirstLine(text).Length < text.Trim().Length;
    }

    /// <summary>
    /// Fills the approval banner for an unconfirmed send. It is display only: there is no
    /// Approve or Deny control and no code path here that reports a decision.
    /// </summary>
    private void SyncApproval(ChatEntry entry)
    {
        _approvalHost.Children.Clear();
        _approval = null;
        if (entry.Role != ChatRole.User || entry.Delivery != ChatDelivery.ConfirmationRequired) return;
        _approval = BuildApprovalCard(entry);
        _approvalHost.Children.Add(_approval);
    }

    private Border BuildApprovalCard(ChatEntry entry)
    {
        var stack = new StackPanel { Orientation = Orientation.Vertical };
        stack.Children.Add(new TextBlock
        {
            Text = "Approval needed \u2014 this build has no approval channel",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = MissionControlTheme.WarningText,
            TextWrapping = TextWrapping.Wrap
        });

        if (!string.IsNullOrWhiteSpace(entry.PendingCommand))
        {
            var command = CreateTextHost(
                new FlowDocument(new Paragraph(new Run(entry.PendingCommand))),
                MissionControlTheme.TextPrimary, mono: true);
            command.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(command);
        }
        else
        {
            stack.Children.Add(new TextBlock
            {
                Text = "The pending command is not available in the transcript.",
                FontSize = 11,
                Foreground = MissionControlTheme.TextMuted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        stack.Children.Add(new TextBlock
        {
            // ConfirmationRequired means the delivery could not be confirmed. It never means
            // "approve this command", so the card must not claim that it does.
            Text = "Delivery could not be confirmed. Make the decision in the agent terminal; "
                + "this card sends nothing and records no decision.",
            FontSize = 11,
            Foreground = MissionControlTheme.TextMuted,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0)
        });

        return new Border
        {
            Background = MissionControlTheme.BannerBackground,
            BorderBrush = MissionControlTheme.WarningText,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 6, 8, 6),
            Child = stack
        };
    }

    /// <summary>
    /// Copy is always offered. Retry, Edit and Fork are hidden while a turn streams or while a
    /// step runs, because the send path cannot take a second prompt then.
    /// </summary>
    private void UpdateActionAvailability()
    {
        var entry = Entry;
        var role = entry?.Role ?? ChatRole.System;
        bool busy = entry is { Streaming: true } or { ToolState: ChatToolStepState.Running };
        bool available = _actionsEnabled && !busy;
        bool conversational = role is ChatRole.User or ChatRole.Assistant or ChatRole.History;

        _copyButton.Visibility = role == ChatRole.System ? Visibility.Collapsed : Visibility.Visible;
        _retryButton.Visibility = role is ChatRole.Assistant or ChatRole.History && available
            ? Visibility.Visible : Visibility.Collapsed;
        _editButton.Visibility = role == ChatRole.User && available ? Visibility.Visible : Visibility.Collapsed;
        _forkButton.Visibility = _forkVisible && conversational && available
            ? Visibility.Visible : Visibility.Collapsed;
        // Buttons appearing or disappearing change the row width, so the bubble re-fits.
        SizeBubble();
    }

    private static string FirstLine(string text)
    {
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0) return trimmed;
        }
        return "";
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
        var foreground = role == ChatRole.History ? MissionControlTheme.TextMuted : MissionControlTheme.TextPrimary;
        switch (block.Kind)
        {
            case ChatBlockKind.Code:
                return BuildCodeBlock(block);
            case ChatBlockKind.Heading:
                return CreateSelectableHost(Inlines(block), foreground, headingLevel: block.HeadingLevel);
            case ChatBlockKind.List:
                return CreateSelectableHost(Inlines(block), foreground,
                    listMarker: block.Ordered ? block.ListNumber + ". " : "• ", listDepth: block.Depth);
            case ChatBlockKind.Quote:
                return BuildQuote(Inlines(block), foreground);
            case ChatBlockKind.Table:
                return BuildTable(block, foreground);
            case ChatBlockKind.Rule:
                return new Border
                {
                    Height = 1,
                    Background = MissionControlTheme.CardBorder,
                    Margin = new Thickness(0, 8, 0, 8)
                };
            default:
                return CreateSelectableHost(Inlines(block), foreground);
        }
    }

    private static IReadOnlyList<ChatInlineSpan> Inlines(ChatBlock block) =>
        block.Inlines is { Count: > 0 } spans ? spans : [new ChatInlineSpan(block.Text, false)];

    private static FrameworkElement BuildQuote(IReadOnlyList<ChatInlineSpan> inlines, Brush foreground) =>
        new Border
        {
            BorderBrush = MissionControlTheme.CardBorder,
            BorderThickness = new Thickness(2, 0, 0, 0),
            Padding = new Thickness(8, 0, 0, 0),
            Margin = new Thickness(0, 2, 0, 6),
            Child = CreateStaticSelectableHost(inlines, MissionControlTheme.TextMuted)
        };

    private FrameworkElement BuildTable(ChatBlock block, Brush foreground)
    {
        int columns = block.Table?.Header.Count ?? 0;
        var table = new Table { CellSpacing = 0, Margin = new Thickness(0) };
        for (int index = 0; index < columns; index++) table.Columns.Add(new TableColumn());
        var group = new TableRowGroup();
        if (block.Table is { } model)
        {
            var header = new TableRow();
            foreach (var cell in model.Header) header.Cells.Add(CreateCell(cell.Text, bold: true));
            group.Rows.Add(header);
            foreach (var row in model.Rows)
            {
                var tableRow = new TableRow();
                foreach (var cell in row.Cells) tableRow.Cells.Add(CreateCell(cell.Text, bold: false));
                group.Rows.Add(tableRow);
            }
        }
        table.RowGroups.Add(group);

        var document = new FlowDocument(table)
        {
            PagePadding = new Thickness(0),
            Foreground = foreground,
            TextAlignment = TextAlignment.Left
        };
        var host = CreateTextHost(document, foreground, mono: false);
        return new Border
        {
            Background = MissionControlTheme.BannerBackground,
            BorderBrush = MissionControlTheme.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 4, 0, 6),
            Child = host
        };

        static TableCell CreateCell(string text, bool bold) => new(new Paragraph(new Run(text)))
        {
            Padding = new Thickness(6, 3, 6, 3),
            BorderBrush = MissionControlTheme.CardBorder,
            BorderThickness = new Thickness(0, 0, 1, 1),
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
        };
    }

    private FrameworkElement BuildCodeBlock(ChatBlock block)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        foreach (var token in ChatSyntaxHighlight.Tokenize(block.Text, block.Language))
        {
            // Copy always reads block.Text, so highlighting never changes the payload.
            var run = new Run(block.Text.Substring(token.Start, token.Length));
            if (ChatSyntaxPalette.Brush(token.Kind) is { } brush) run.Foreground = brush;
            paragraph.Inlines.Add(run);
        }
        var code = CreateTextHost(new FlowDocument(paragraph), MissionControlTheme.TextSecondary, mono: true);

        var copy = CreateActionButton("Copy", 10);
        copy.Style = (Style)FindResource("ChatButton");
        copy.HorizontalAlignment = HorizontalAlignment.Right;
        copy.VerticalAlignment = VerticalAlignment.Top;
        copy.Margin = new Thickness(0, 2, 2, 0);
        copy.Click += (_, _) => WriteText(block.Text, copy);
        copy.Name = "CodeCopy";

        var host = new Grid();
        host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(code, 1);
        host.Children.Add(code);
        host.Children.Add(copy);
        return new Border
        {
            Background = MissionControlTheme.BannerBackground,
            BorderBrush = MissionControlTheme.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 4, 0, 4),
            Child = host
        };
    }

    private static Button? CodeCopyButton(UIElement visual) =>
        visual is Border { Child: Grid grid } ? grid.Children.OfType<Button>().FirstOrDefault() : null;

    private static RichTextBox CreateStaticSelectableHost(IReadOnlyList<ChatInlineSpan> inlines, Brush foreground)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        foreach (var span in inlines) paragraph.Inlines.Add(CreateInline(span));
        return CreateTextHost(new FlowDocument(paragraph), foreground, mono: false);
    }

    private RichTextBox CreateSelectableHost(IReadOnlyList<ChatInlineSpan> inlines,
        Brush foreground, int headingLevel = 0, string? listMarker = null, int listDepth = 0)
    {
        var paragraph = new Paragraph
        {
            Margin = new Thickness(listDepth * 14, 0, 0, 0)
        };
        if (listMarker is not null)
        {
            paragraph.Inlines.Add(new Run(listMarker) { Foreground = MissionControlTheme.TextMuted });
        }
        foreach (var span in inlines) paragraph.Inlines.Add(CreateInline(span));

        var host = CreateTextHost(new FlowDocument(paragraph), foreground, mono: false);
        if (headingLevel > 0)
        {
            host.SetBinding(TextElement.FontSizeProperty, new System.Windows.Data.Binding
            {
                Path = new PropertyPath(TextElement.FontSizeProperty),
                Source = this,
                Converter = new HeadingFontSizeConverter(),
                ConverterParameter = headingLevel
            });
        }
        return host;
    }

    private static RichTextBox CreateTextHost(FlowDocument document, Brush foreground, bool mono)
    {
        document.PagePadding = new Thickness(0);
        document.Foreground = foreground;
        document.TextAlignment = TextAlignment.Left;
        document.FontFamily = mono ? MonoFont : ProseFont;

        var host = new RichTextBox
        {
            Document = document,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
            IsUndoEnabled = false,
            IsDocumentEnabled = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 1, 0, 1),
            Foreground = foreground,
            CaretBrush = MissionControlTheme.TextPrimary,
            SelectionBrush = MissionControlTheme.AccentBlue,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            // Keyboard focus reaches every block, so selection does not need a mouse click.
            IsTabStop = true
        };
        // FlowDocument defaults to 16 DIPs, ignoring the independent chat text size.
        document.SetBinding(TextElement.FontSizeProperty, new System.Windows.Data.Binding
        {
            Source = host, Path = new PropertyPath(TextElement.FontSizeProperty)
        });
        SpellCheck.SetIsEnabled(host, false);
        host.PreviewMouseWheel += ForwardMouseWheel;
        return host;
    }

    private static Inline CreateInline(ChatInlineSpan span)
    {
        if (span.LinkHref is { } href && Uri.TryCreate(href, UriKind.Absolute, out var uri))
        {
            var label = new Run(span.Text);
            if (span.IsBold) label.FontWeight = FontWeights.SemiBold;
            if (span.IsItalic) label.FontStyle = FontStyles.Italic;
            var link = new Hyperlink(label)
            {
                NavigateUri = uri,
                Foreground = MissionControlTheme.AccentBlue,
                TextDecorations = null
            };
            link.RequestNavigate += (_, args) =>
            {
                args.Handled = true;
                OpenExternal(args.Uri);
            };
            return link;
        }

        var run = new Run(span.Text);
        if (span.IsCode)
        {
            run.FontFamily = MonoFont;
            run.Foreground = MissionControlTheme.AccentBlue;
        }
        if (span.IsBold) run.FontWeight = FontWeights.SemiBold;
        if (span.IsItalic) run.FontStyle = FontStyles.Italic;
        return run;
    }

    /// <summary>Opens a link in the default browser. The app window never navigates.</summary>
    private static void OpenExternal(Uri uri)
    {
        try
        {
            CanvasDesktop.Agent.AiServices.OpenBrowser(uri);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception
            or InvalidOperationException or NotSupportedException)
        {
        }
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
        // "Copied" is wider than "Copy": refit the bubble that holds this button.
        SizeBubble();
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
                SizeBubble();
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

    private static Button CreateActionButton(string text, double fontSize = 11) => new()
    {
        Content = text,
        Appearance = ControlAppearance.Secondary,
        FontFamily = ProseFont,
        FontSize = fontSize,
        Padding = new Thickness(5, 2, 5, 2),
        Margin = new Thickness(0, 0, 3, 0),
        MinHeight = 24,
        MinWidth = 0,
        Focusable = true
    };

    private static ChatRowLayout LayoutFor(ChatRole role) => role switch
    {
        ChatRole.User => ChatRowLayout.User,
        ChatRole.Assistant or ChatRole.History or ChatRole.FileDiff => ChatRowLayout.Assistant,
        _ => ChatRowLayout.Tool
    };
}

/// <summary>The three transcript row shapes.</summary>
internal enum ChatRowLayout
{
    User,
    Assistant,
    Tool
}

/// <summary>Row geometry shared by the transcript rows.</summary>
internal static class AgentChatLayout
{
    /// <summary>A prompt bubble never grows past this fraction of the transcript width.</summary>
    internal const double UserBubbleWidthRatio = 0.78;

    /// <summary>A prompt bubble never shrinks past this width, so a glyph stays readable.</summary>
    internal const double MinimumUserBubbleWidth = 48;

    /// <summary>One duration format for steps, answers and the busy indicator.</summary>
    internal static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;
        // Invariant: the duration must read the same on every user locale.
        if (duration.TotalSeconds < 10)
            return duration.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s";
        if (duration.TotalSeconds < 60) return ((int)duration.TotalSeconds).ToString() + " s";
        return $"{(int)duration.TotalMinutes} m {duration.Seconds:00} s";
    }

    /// <summary>Elapsed time of a running turn, as minutes and seconds.</summary>
    internal static string FormatElapsed(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        return $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}";
    }
}

/// <summary>The single code palette. Unknown kinds keep the default code colour.</summary>
internal static class ChatSyntaxPalette
{
    internal static Brush? Brush(ChatTokenKind kind) => kind switch
    {
        ChatTokenKind.Keyword => Keyword,
        ChatTokenKind.String => Literal,
        ChatTokenKind.Number => Number,
        ChatTokenKind.Comment => Comment,
        ChatTokenKind.Type => Type,
        ChatTokenKind.Addition => Addition,
        ChatTokenKind.Deletion => Deletion,
        _ => null
    };

    private static readonly SolidColorBrush Keyword = Freeze("#C792EA");
    private static readonly SolidColorBrush Literal = Freeze("#A3BE8C");
    private static readonly SolidColorBrush Number = Freeze("#F78C6C");
    private static readonly SolidColorBrush Comment = Freeze("#64748B");
    private static readonly SolidColorBrush Type = Freeze("#7DD3FC");
    private static readonly SolidColorBrush Addition = Freeze("#86EFAC");
    private static readonly SolidColorBrush Deletion = Freeze("#FCA5A5");

    private static SolidColorBrush Freeze(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}

/// <summary>Scales heading text with the chat font size instead of hard-coding it.</summary>
internal sealed class HeadingFontSizeConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        double size = value is double sizeValue && sizeValue > 0 ? sizeValue : 13;
        int level = parameter is int levelValue ? levelValue : 3;
        double scale = level switch
        {
            1 => 1.45,
            2 => 1.3,
            3 => 1.18,
            _ => 1.06
        };
        return Math.Round(size * scale, 1);
    }

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) =>
        throw new NotSupportedException();
}



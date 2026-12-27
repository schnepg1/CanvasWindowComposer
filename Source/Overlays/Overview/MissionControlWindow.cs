using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;
using Wpf.Ui.Markup;
using Button = Wpf.Ui.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace CanvasDesktop.Overlays;

/// <summary>
/// State snapshot for agent terminal observation and action controls in Mission Control.
/// </summary>
internal sealed record AgentTerminalState(
    bool IsBusy,
    bool IsLive,
    string? Address,
    string? AgentState,
    string? WorkingDirectory,
    string FeedbackMessage,
    bool CanEditDirectory
);

internal sealed class MissionControlWindow : FluentWindow
{
    private readonly StackPanel _body = new() { Margin = new(16, 12, 16, 16) };
    private readonly Grid _content = new();
    private readonly ScrollViewer _details = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock _feedback = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _terminalHost = new() { Margin = new(10, 0, 10, 10), CornerRadius = new(8), ClipToBounds = true };
    private readonly Border _feedbackBanner = new()
    {
        Background = MissionControlTheme.BannerBackground,
        BorderBrush = MissionControlTheme.BannerBorder,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(10, 8, 10, 8),
        Margin = new Thickness(0, 4, 0, 8)
    };
    private readonly CancellationTokenSource _lifetime = new();
    private readonly IAgentSessionManager _herdr;
    private TextBox? _initialInput;
    private IAgentConsolePane? _terminalPane;

    private Button? _launchButton;
    private Button? _watchButton;
    private Button? _controlButton;
    private Button? _refreshButton;
    private Button? _externalButton;
    private ComboBox? _agentSelector;
    private TextBox? _directoryInput;
    private AgentTerminalState _currentState = new(false, false, null, null, null, "Ready", true);
    private AgentRuntimeView? _runtimeView;
    private TextBlock? _plugSummary;
    private TextBlock? _runtimeFeedback;
    private Button? _resendContext;
    private Func<AgentProfile>? _selectedProfile;
    private Action? _popOut;
    private Action<AgentCardTranscriptSummary>? _publishSummary;
    private Action<AgentCardTranscriptSummary>? _summaryRelay;

    internal event Action? TerminalLayoutChanged;
    internal event Action? ExternalTerminalOpened;
    internal bool HasExpandedTerminal => _terminalPane != null;

    internal void SelectProfile(string id)
    {
        if (_agentSelector is not { } selector) return;
        var saved = _herdr.FindAgent(id);
        selector.SelectedItem = selector.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => item.Tag is AgentProfile profile && profile.Id == saved.Id);
        if (selector.SelectedIndex < 0) selector.SelectedIndex = 0;
    }

    internal ComboBox? AgentSelector => _agentSelector;
    internal Button? LaunchButton => _launchButton;
    internal Button? ResendContextButton => _resendContext;
    internal TextBox? DirectoryInput => _directoryInput;
    internal AgentRuntimeView? RuntimeView => _runtimeView;
    internal IAgentConsolePane? TerminalPane => _terminalPane;
    internal Button? WatchButton => _watchButton;

    /// <summary>Applies the current chat/terminal text size to the docked pane.</summary>
    internal void ApplyFontScale()
    {
        if (_terminalPane is null) return;
        _terminalPane.FontSize = _terminalPane is AgentChatPane
            ? AgentCardScale.ChatFontSize
            : AgentCardScale.TerminalFontSize;
    }

    private void DetachSummaryRelay()
    {
        if (_summaryRelay is { } relay && _terminalPane is AgentChatPane chat)
            chat.SummaryChanged -= relay;
        _summaryRelay = null;
    }

    public MissionControlWindow(IntPtr owner, IAgentSessionManager herdr)
    {
        _herdr = herdr;
        if (owner != IntPtr.Zero) new WindowInteropHelper(this).Owner = owner;
        Title = "Mission Control";
        Width = 490;
        Height = 580;
        MinWidth = 380;
        MinHeight = 440;
        ShowInTaskbar = false;
        Topmost = true;
        ExtendsContentIntoTitleBar = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        WindowBackdropType = WindowBackdropType.Mica;
        Resources.MergedDictionaries.Add(new ThemesDictionary { Theme = ApplicationTheme.Dark });
        Resources.MergedDictionaries.Add(new ControlsDictionary());
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        Background = MissionControlTheme.WindowBackground;
        Foreground = MissionControlTheme.ForegroundBright;

        var root = new DockPanel();
        var title = new TitleBar { Title = Title, ShowMaximize = false, ShowMinimize = false };
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);

        var feedbackDock = new DockPanel();
        var feedbackIcon = new SymbolIcon
        {
            Symbol = SymbolRegular.Info16,
            FontSize = 14,
            Foreground = MissionControlTheme.AccentBlue,
            Margin = new Thickness(0, 0, 8, 0)
        };
        DockPanel.SetDock(feedbackIcon, Dock.Left);
        feedbackDock.Children.Add(feedbackIcon);
        _feedback.FontSize = 12;
        _feedback.Foreground = MissionControlTheme.TextFeedback;
        feedbackDock.Children.Add(_feedback);
        _feedbackBanner.Child = feedbackDock;

        _details.Content = _body;
        _content.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        _content.RowDefinitions.Add(new() { Height = new(0) });
        _content.Children.Add(_details);
        Grid.SetRow(_terminalHost, 1);
        _content.Children.Add(_terminalHost);
        root.Children.Add(_content);
        Content = root;
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(this);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !HasExpandedTerminal) Close(); };
        Closed += (_, _) => { DetachSummaryRelay(); _terminalPane?.Dispose(); _lifetime.Cancel(); _lifetime.Dispose(); };
    }

    public void Present()
    {
        Show();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
        {
            if (!IsVisible) return;
            Activate();
            _initialInput?.Focus();
        }));
    }

    public void ShowMissions(IReadOnlyList<ZoneView> missions, Func<string, bool> create, Action<ZoneView> jump,
        Action<ZoneView> inspect, Func<ZoneView, bool>? delete = null)
    {
        _body.Children.Clear();

        var hero = new StackPanel();
        hero.Children.Add(new TextBlock
        {
            Text = "Missions on this Desktop",
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = MissionControlTheme.TextPrimary
        });
        hero.Children.Add(new TextBlock
        {
            Text = missions.Count == 1 ? "1 active mission" : $"{missions.Count} active missions",
            FontSize = 11.5,
            Foreground = MissionControlTheme.TextMuted,
            Margin = new Thickness(0, 2, 0, 0)
        });
        _body.Children.Add(CreateCard(hero));

        var listStack = new StackPanel();
        listStack.Children.Add(SectionTitle("Active Missions", "Jump to a mission on the canvas or inspect its agents"));

        if (missions.Count == 0)
        {
            listStack.Children.Add(new TextBlock
            {
                Text = "No missions on this desktop. Create one below at the current camera position.",
                FontStyle = FontStyles.Italic,
                Foreground = MissionControlTheme.TextSubtle,
                Margin = new Thickness(0, 4, 0, 4)
            });
        }
        else
        {
            foreach (var mission in missions)
            {
                var row = new Border
                {
                    Background = MissionControlTheme.CardRowBackground,
                    BorderBrush = MissionControlTheme.CardRowBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 2, 0, 4)
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var icon = new SymbolIcon { Symbol = SymbolRegular.Sparkle20, FontSize = 16, Foreground = MissionControlTheme.AccentPurple, Margin = new Thickness(0, 0, 8, 0) };
                Grid.SetColumn(icon, 0);
                grid.Children.Add(icon);

                var nameBlock = new TextBlock
                {
                    Text = MissionName(mission),
                    FontWeight = FontWeights.SemiBold,
                    Foreground = MissionControlTheme.TextPrimary,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(nameBlock, 1);
                grid.Children.Add(nameBlock);

                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                var jumpBtn = ActionButton("Jump", () => jump(mission), SymbolRegular.Location20);
                jumpBtn.Margin = new Thickness(0, 0, 4, 0);
                var inspectBtn = ActionButton("Inspect", () => inspect(mission), SymbolRegular.ArrowUpRight20);
                inspectBtn.Margin = new Thickness(0, 0, delete != null ? 4 : 0, 0);
                actions.Children.Add(jumpBtn);
                actions.Children.Add(inspectBtn);
                if (delete != null)
                {
                    var deleteBtn = ActionButton("Delete", () =>
                    {
                        if (!delete(mission)) _feedback.Text = "Could not delete mission.";
                    }, SymbolRegular.Delete20);
                    deleteBtn.Margin = new Thickness(0);
                    actions.Children.Add(deleteBtn);
                }

                Grid.SetColumn(actions, 2);
                grid.Children.Add(actions);

                row.Child = grid;
                listStack.Children.Add(row);
            }
        }
        _body.Children.Add(CreateCard(listStack));

        var createCard = CreateCard(BuildNameEntry("Mission name", "New mission", create, "Could not save the mission at this position.", SymbolRegular.Add20));
        _body.Children.Add(createCard);
        _body.Children.Add(_feedbackBanner);
    }

    public void ShowMission(ZoneView mission, IReadOnlyList<MissionAgentCard> cards, Action<MissionAgentCard> inspect,
        Func<bool, bool> setLocked, Func<string, bool> addAgent, Func<bool>? deleteMission = null,
        Action? backToMissions = null, Func<MissionAgentCard, bool>? deleteAgent = null,
        IReadOnlyList<AgentTemplate>? templates = null, Func<AgentTemplate, bool>? addAgentFromTemplate = null)
    {
        _body.Children.Clear();

        if (backToMissions != null)
        {
            var back = new Button
            {
                Content = "All Missions",
                Icon = new SymbolIcon { Symbol = SymbolRegular.ArrowUndo20, FontSize = 14, Foreground = MissionControlTheme.TextMuted, Margin = new Thickness(0, 0, 6, 0) },
                Appearance = ControlAppearance.Transparent,
                Margin = new Thickness(0, 0, 0, 8),
                Padding = new Thickness(8, 4, 10, 4),
                FontSize = 12,
                Foreground = MissionControlTheme.TextMuted
            };
            back.Click += (_, _) => backToMissions();
            _body.Children.Add(back);
        }

        var hero = new StackPanel();
        var titleRow = new Grid();
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = MissionName(mission),
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = MissionControlTheme.TextPrimary,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetColumn(titleText, 0);
        titleRow.Children.Add(titleText);

        var headerActions = new StackPanel { Orientation = Orientation.Horizontal };
        var lockBtn = LockButton(mission.MissionPositionLocked, setLocked);
        headerActions.Children.Add(lockBtn);
        if (deleteMission != null)
        {
            var deleteBtn = ActionButton("Delete mission", () =>
            {
                if (!deleteMission()) _feedback.Text = "Could not delete mission.";
            }, SymbolRegular.Delete20);
            deleteBtn.Margin = new Thickness(6, 0, 0, 0);
            headerActions.Children.Add(deleteBtn);
        }
        Grid.SetColumn(headerActions, 1);
        titleRow.Children.Add(headerActions);
        hero.Children.Add(titleRow);

        var countText = new TextBlock
        {
            Text = cards.Count == 1 ? "1 agent assigned" : $"{cards.Count} agents assigned",
            FontSize = 11.5,
            Foreground = MissionControlTheme.TextMuted,
            Margin = new Thickness(0, 4, 0, 0)
        };
        hero.Children.Add(countText);
        _body.Children.Add(CreateCard(hero));

        var agentsStack = new StackPanel();
        agentsStack.Children.Add(SectionTitle("Mission Agents", "Select an agent to inspect its status and launch its terminal"));

        if (cards.Count == 0)
        {
            agentsStack.Children.Add(new TextBlock
            {
                Text = "No agents in this mission yet. Add an agent below.",
                FontStyle = FontStyles.Italic,
                Foreground = MissionControlTheme.TextSubtle,
                Margin = new Thickness(0, 4, 0, 4)
            });
        }
        else
        {
            foreach (var card in cards)
            {
                var row = new Border
                {
                    Background = MissionControlTheme.CardRowBackground,
                    BorderBrush = MissionControlTheme.CardRowBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 2, 0, 4)
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var icon = new SymbolIcon { Symbol = SymbolRegular.Bot20, FontSize = 16, Foreground = MissionControlTheme.AccentBlue, Margin = new Thickness(0, 0, 8, 0) };
                Grid.SetColumn(icon, 0);
                grid.Children.Add(icon);

                var nameBlock = new TextBlock
                {
                    Text = card.Name,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = MissionControlTheme.TextPrimary,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(nameBlock, 1);
                grid.Children.Add(nameBlock);

                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                var inspectBtn = ActionButton("Inspect", () => inspect(card), SymbolRegular.ArrowUpRight20);
                inspectBtn.Margin = new Thickness(0, 0, deleteAgent != null ? 4 : 0, 0);
                actions.Children.Add(inspectBtn);

                if (deleteAgent != null)
                {
                    var deleteBtn = ActionButton("Delete", () =>
                    {
                        if (!deleteAgent(card)) _feedback.Text = "Could not delete agent.";
                    }, SymbolRegular.Delete20);
                    deleteBtn.Margin = new Thickness(0);
                    actions.Children.Add(deleteBtn);
                }

                Grid.SetColumn(actions, 2);
                grid.Children.Add(actions);

                row.Child = grid;
                agentsStack.Children.Add(row);
            }
        }
        _body.Children.Add(CreateCard(agentsStack));

        var addAgentCard = CreateCard(BuildNameEntry("Agent name", "Add agent", addAgent, "Could not add the agent to this mission.", SymbolRegular.Add20));
        _body.Children.Add(addAgentCard);

        if (addAgentFromTemplate != null && templates is { Count: > 0 })
        {
            _body.Children.Add(CreateCard(BuildTemplateEntry(templates, addAgentFromTemplate)));
        }

        _body.Children.Add(_feedbackBanner);
    }

    private FrameworkElement BuildTemplateEntry(
        IReadOnlyList<AgentTemplate> templates,
        Func<AgentTemplate, bool> addAgentFromTemplate)
    {
        var panel = new StackPanel();
        panel.Children.Add(SectionTitle("Add from Template", "Instantiate a saved agent template into this mission"));

        var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var selector = new ComboBox
        {
            ItemsSource = templates,
            DisplayMemberPath = nameof(AgentTemplate.Name),
            SelectedIndex = 0,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        System.Windows.Automation.AutomationProperties.SetName(selector, "Agent template");
        Grid.SetColumn(selector, 0);
        grid.Children.Add(selector);

        var addButton = ActionButton("Add template", () =>
        {
            if (selector.SelectedItem is not AgentTemplate selected)
            {
                _feedback.Text = "Select an agent template.";
                return;
            }
            if (!addAgentFromTemplate(selected))
                _feedback.Text = "Could not add the template agent to this mission.";
        }, SymbolRegular.Sparkle20, ControlAppearance.Secondary);
        addButton.Margin = new Thickness(0);
        Grid.SetColumn(addButton, 1);
        grid.Children.Add(addButton);

        panel.Children.Add(grid);
        return panel;
    }

    private FrameworkElement BuildNameEntry(string label, string action, Func<string, bool> submit, string error, SymbolRegular symbol)
    {
        var panel = new StackPanel();
        panel.Children.Add(SectionTitle(action, $"Enter a name to {action.ToLowerInvariant()}"));

        var grid = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var input = new TextBox
        {
            PlaceholderText = label,
            MaxLength = 120,
            Margin = new Thickness(0, 0, 8, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(input, label);
        _initialInput = input;
        Grid.SetColumn(input, 0);
        grid.Children.Add(input);

        void Submit()
        {
            string name = input.Text.Trim();
            if (name.Length == 0) { _feedback.Text = $"Enter a {label.ToLowerInvariant()}."; return; }
            if (!submit(name)) _feedback.Text = error;
            else input.Clear();
        }

        input.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Submit(); } };

        var submitButton = ActionButton(action, Submit, symbol, ControlAppearance.Primary);
        submitButton.Margin = new Thickness(0);
        Grid.SetColumn(submitButton, 1);
        grid.Children.Add(submitButton);

        panel.Children.Add(grid);
        return panel;
    }

    public void ShowAgent(ZoneView? mission, MissionAgentCard card, AgentStatusReport? status, string? folder,
        Func<bool, bool> setLocked, Func<string, bool>? saveFolder, Action showMission,
        Func<AgentProfile, string, CancellationToken, Task<AgentRuntimeResult>>? start = null,
        Func<CancellationToken, Task<AgentRuntimeResult>>? resend = null, Action? refresh = null,
        Action? popOut = null, Action<AgentCardTranscriptSummary>? publishSummary = null)
    {
        _popOut = popOut;
        _publishSummary = publishSummary;
        _body.Children.Clear();

        if (mission != null)
        {
            var back = new Button
            {
                Content = "Back to " + MissionName(mission),
                Icon = new SymbolIcon { Symbol = SymbolRegular.ArrowUndo20, FontSize = 14, Foreground = MissionControlTheme.TextMuted, Margin = new Thickness(0, 0, 6, 0) },
                Appearance = ControlAppearance.Transparent,
                Margin = new Thickness(0, 0, 0, 8),
                Padding = new Thickness(8, 4, 10, 4),
                FontSize = 12,
                Foreground = MissionControlTheme.TextMuted
            };
            back.Click += (_, _) => showMission();
            _body.Children.Add(back);
        }

        var heroStack = new StackPanel();
        var headerGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var avatar = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(18),
            Background = MissionControlTheme.AvatarBackground,
            Margin = new Thickness(0, 0, 10, 0),
            Child = new SymbolIcon { Symbol = SymbolRegular.Bot20, FontSize = 20, Foreground = MissionControlTheme.AccentBlue }
        };
        Grid.SetColumn(avatar, 0);
        headerGrid.Children.Add(avatar);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleText = new TextBlock
        {
            Text = card.Name,
            FontSize = 18,
            FontWeight = FontWeights.Bold,
            Foreground = MissionControlTheme.TextPrimary,
            TextWrapping = TextWrapping.Wrap
        };
        titleStack.Children.Add(titleText);

        var pillRow = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        var rolePill = new Border
        {
            Background = MissionControlTheme.CardRowBackground,
            BorderBrush = MissionControlTheme.CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 0, 6, 0),
            Child = new TextBlock
            {
                Text = card.Role,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = MissionControlTheme.TextMuted
            }
        };
        pillRow.Children.Add(rolePill);
        if (!string.IsNullOrWhiteSpace(card.TaskId))
        {
            var taskPill = new Border
            {
                Background = MissionControlTheme.CardRowBackground,
                BorderBrush = MissionControlTheme.SubtleBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6, 2, 6, 2),
                Child = new TextBlock
                {
                    Text = card.TaskId,
                    FontSize = 10,
                    Foreground = MissionControlTheme.TextSubtle
                }
            };
            pillRow.Children.Add(taskPill);
        }
        titleStack.Children.Add(pillRow);
        Grid.SetColumn(titleStack, 1);
        headerGrid.Children.Add(titleStack);
        heroStack.Children.Add(headerGrid);

        var statusColor = status != null ? TelemetryStatusPill.ColorFor(status.State) : Color.FromRgb(148, 163, 184);
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var statusDot = new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(statusColor),
            Margin = new Thickness(2, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        statusRow.Children.Add(statusDot);

        string statusText = status == null
            ? "No workflow status reported."
            : $"{status.State}" + (status.Detail.Length > 0 ? " · " + status.Detail : "");
        statusRow.Children.Add(new TextBlock
        {
            Text = statusText,
            FontSize = 12,
            Foreground = MissionControlTheme.TextFeedback,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        });
        heroStack.Children.Add(statusRow);

        if (status?.Timestamp is { } timestamp && timestamp != default)
        {
            heroStack.Children.Add(new TextBlock
            {
                Text = "Last workflow update: " + timestamp.ToLocalTime().ToString("g"),
                FontSize = 11,
                Foreground = MissionControlTheme.TextSubtle,
                Margin = new Thickness(16, 2, 0, 0)
            });
        }
        if (!string.IsNullOrWhiteSpace(card.Prompt))
        {
            var promptPill = new Border
            {
                Background = MissionControlTheme.CardRowBackground,
                BorderBrush = MissionControlTheme.CardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 6, 0, 0),
                Child = new TextBlock
                {
                    Text = "Prompt: " + card.Prompt,
                    FontSize = 11.5,
                    Foreground = MissionControlTheme.AccentPurple,
                    TextWrapping = TextWrapping.Wrap
                }
            };
            heroStack.Children.Add(promptPill);
        }
        _body.Children.Add(CreateCard(heroStack));

        var directory = new TextBox
        {
            Text = folder ?? "",
            PlaceholderText = "Local working folder",
            Icon = new SymbolIcon { Symbol = SymbolRegular.Folder20, FontSize = 16, Foreground = MissionControlTheme.TextMuted },
            Margin = new Thickness(0, 6, 0, 8)
        };
        System.Windows.Automation.AutomationProperties.SetName(directory, "Local working folder");
        _directoryInput = directory;

        var settingsStack = new StackPanel();
        settingsStack.Children.Add(SectionTitle("Working Environment", "Folder where the agent creates and modifies files"));
        settingsStack.Children.Add(directory);

        var settingsButtons = new WrapPanel();
        if (saveFolder != null)
        {
            settingsButtons.Children.Add(ActionButton("Save working folder", () =>
            {
                _feedback.Text = saveFolder(directory.Text.Trim())
                    ? "Working folder saved." : "Choose an existing local working folder.";
            }, SymbolRegular.Save20));
        }
        if (mission != null)
        {
            settingsButtons.Children.Add(LockButton(mission.MissionPositionLocked, setLocked));
        }
        settingsStack.Children.Add(settingsButtons);

        var settingsCard = CreateCard(settingsStack);
        _body.Children.Add(settingsCard);

        var launchStack = new StackPanel();
        launchStack.Children.Add(SectionTitle("Autonomous Agent Runtime", "Select an AI agent and launch a Herdr background terminal"));

        var selector = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 6, 0, 10)
        };
        foreach (var agent in _herdr.SupportedAgents)
        {
            selector.Items.Add(new ComboBoxItem
            {
                Tag = agent,
                Content = BuildAgentItemContent(agent)
            });
        }
        selector.SelectedIndex = 0;
        _agentSelector = selector;

        var launch = new Button
        {
            Appearance = ControlAppearance.Secondary,
            Margin = new Thickness(0, 0, 0, 10),
            Padding = new Thickness(18, 9, 18, 9),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Cursor = Cursors.Hand
        };
        _launchButton = launch;

        AgentProfile GetSelectedAgent()
        {
            if (selector.SelectedItem is ComboBoxItem item && item.Tag is AgentProfile profile) return profile;
            if (selector.SelectedItem is AgentProfile directProfile) return directProfile;
            return _herdr.DefaultAgent;
        }
        _selectedProfile = GetSelectedAgent;
        _currentState = _currentState with { CanEditDirectory = saveFolder != null };

        selector.SelectionChanged += (_, _) =>
        {
            ApplyTerminalState(_currentState, GetSelectedAgent());
        };

        launchStack.Children.Add(selector);
        launchStack.Children.Add(launch);

        var actions = new WrapPanel();
        _watchButton = ActionButton("Watch terminal", () => { }, SymbolRegular.Eye20);
        _controlButton = ActionButton("Take control", () => { }, SymbolRegular.Keyboard20);
        _refreshButton = ActionButton("Refresh", () => { }, SymbolRegular.ArrowClockwise20);
        _externalButton = ActionButton("Open externally", () => { }, SymbolRegular.ArrowUpRight20);
        var collapse = ActionButton("Detach terminal", () => { }, SymbolRegular.Dismiss20);
        collapse.Visibility = Visibility.Collapsed;

        if (_popOut != null)
        {
            var popOutButton = ActionButton("Pop out", () => _popOut(), SymbolRegular.Open20);
            actions.Children.Add(popOutButton);
        }
        actions.Children.Add(_watchButton);
        actions.Children.Add(_controlButton);
        actions.Children.Add(_refreshButton);
        actions.Children.Add(_externalButton);
        actions.Children.Add(collapse);
        launchStack.Children.Add(actions);

        var launchCard = CreateCard(launchStack);
        _body.Children.Add(launchCard);
        _body.Children.Add(_feedbackBanner);

        var plugs = new StackPanel();
        plugs.Children.Add(SectionTitle("Agent plugs", ""));
        _plugSummary = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = MissionControlTheme.TextFeedback };
        _runtimeFeedback = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = MissionControlTheme.TextFeedback };
        _resendContext = ActionButton(AgentRuntimeView.PendingLabel, () => { }, SymbolRegular.ArrowClockwise20);
        _resendContext.Visibility = Visibility.Collapsed;
        plugs.Children.Add(_plugSummary);
        plugs.Children.Add(_resendContext);
        plugs.Children.Add(_runtimeFeedback);
        _body.Children.Add(CreateCard(plugs));

        void Expand(bool observe)
        {
            if (_terminalPane == null)
            {
                var profile = _herdr.FindAgent(card.Layout.AgentRole);
                // The chat pane resolves its changed-file chips against this folder. Without
                // it every chip claims the file is outside the card folder, which is false.
                _terminalPane = AgentConsolePaneFactory.Create(
                    _herdr, card.Id, profile, card.Layout.AgentConsoleMode,
                    folder ?? card.Layout.AgentWorkingFolder);
                // The folder field can change after the pane exists; chips must read it then,
                // not the snapshot taken here.
                if (_terminalPane is AgentChatPane chat)
                {
                    chat.WorkingFolderProvider = () => string.IsNullOrWhiteSpace(directory.Text)
                        ? folder ?? card.Layout.AgentWorkingFolder
                        : directory.Text.Trim();
                    if (_publishSummary is { } publish)
                    {
                        _summaryRelay = publish;
                        chat.SummaryChanged += _summaryRelay;
                    }
                }
                ApplyFontScale();
                _terminalPane.StatusChanged += message => _feedback.Text = message;
                _terminalHost.Child = _terminalPane.Visual;
                settingsCard.Visibility = Visibility.Collapsed;
                _content.RowDefinitions[0].Height = GridLength.Auto;
                _details.MaxHeight = 220;
                _content.RowDefinitions[1].Height = new(1, GridUnitType.Star);
                collapse.Visibility = Visibility.Visible;
                TerminalLayoutChanged?.Invoke();
            }
            _ = _terminalPane.Attach(observe);
        }

        collapse.Click += (_, _) =>
        {
            DetachSummaryRelay();
            _terminalPane?.Dispose();
            _terminalPane = null;
            _terminalHost.Child = null;
            settingsCard.Visibility = Visibility.Visible;
            _content.RowDefinitions[0].Height = new(1, GridUnitType.Star);
            _details.MaxHeight = double.PositiveInfinity;
            _content.RowDefinitions[1].Height = new(0);
            collapse.Visibility = Visibility.Collapsed;
            _feedback.Text = "Detached. The agent session is still available.";
            TerminalLayoutChanged?.Invoke();
        };

        async Task Run(Func<CancellationToken, Task> action)
        {
            var token = _lifetime.Token;
            _currentState = _currentState with { IsBusy = true, FeedbackMessage = "Checking Herdr…" };
            ApplyTerminalState(_currentState, GetSelectedAgent());
            try
            {
                await action(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is HerdrException or InvalidOperationException or System.ComponentModel.Win32Exception
                or System.Text.Json.JsonException or System.IO.IOException or ArgumentException or KeyNotFoundException)
            {
                if (!token.IsCancellationRequested)
                {
                    _currentState = _currentState with { IsBusy = false, FeedbackMessage = ex.Message };
                    ApplyTerminalState(_currentState, GetSelectedAgent());
                }
            }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    _currentState = _currentState with { IsBusy = false };
                    ApplyTerminalState(_currentState, GetSelectedAgent());
                }
            }
        }

        launch.Click += async (_, _) => await Run(async token =>
        {
            if (start == null) return;
            // Closing Mission Control must not abort an in-flight launch or initial plug injection.
            var result = await start(GetSelectedAgent(), directory.Text.Trim(), CancellationToken.None);
            if (token.IsCancellationRequested) return;
            if (result.Terminal != null) UpdateObservedTerminal(result.Terminal, true);
            if (result.Delivery.Message != null)
                _currentState = _currentState with { FeedbackMessage = result.Delivery.Message };
        });
        _resendContext.Click += async (_, _) =>
        {
            if (resend == null || _runtimeView?.Action != AgentContextAction.Pending) return;
            var result = await resend(CancellationToken.None);
            if (!_lifetime.IsCancellationRequested && result.Delivery.Message != null)
                _runtimeFeedback.Text = result.Delivery.Message;
        };
        _watchButton.Click += (_, _) => Expand(observe: true);
        _controlButton.Click += (_, _) => Expand(observe: false);
        _externalButton.Click += async (_, _) => await Run(async token =>
        {
            if (_currentState.Address is not { } address) return;
            await _herdr.Open(card.Id, address, observe: false, token);
            ExternalTerminalOpened?.Invoke();
        });
        _refreshButton.Click += (_, _) => refresh?.Invoke();

        // Initial visual state
        ApplyTerminalState(_currentState, GetSelectedAgent());
    }

    internal void UpdateAgentRuntime(AgentRuntimeView view)
    {
        Dispatcher.VerifyAccess();
        _runtimeView = view;
        if (_plugSummary == null || _resendContext == null || _runtimeFeedback == null) return;
        _plugSummary.Text = view.PlugSummary;
        _runtimeFeedback.Text = view.Feedback ?? "";
        _runtimeFeedback.Visibility = view.Feedback == null ? Visibility.Collapsed : Visibility.Visible;
        _resendContext.Content = view.ActionLabel;
        _resendContext.IsEnabled = view.Action == AgentContextAction.Pending;
        _resendContext.Visibility = view.Action == AgentContextAction.Hidden ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void UpdateObservedTerminal(HerdrSessions.Terminal? terminal, bool connected)
    {
        Dispatcher.VerifyAccess();
        if (_selectedProfile == null) return;
        string feedback = !connected ? "Herdr disconnected" : terminal switch
        {
            { IsUncertain: true } => "The linked terminal could not be verified.",
            { IsLive: true } live => $"{live.Address} · {live.AgentState ?? "No status reported"}",
            { } ended => $"{ended.Address} · Session ended",
            _ => "No Herdr terminal linked."
        };
        _currentState = _currentState with
        {
            IsLive = terminal?.IsLive == true,
            Address = terminal?.Address,
            AgentState = terminal?.AgentState,
            WorkingDirectory = terminal?.WorkingDirectory,
            FeedbackMessage = feedback
        };
        ApplyTerminalState(_currentState, _selectedProfile());
    }

    private void ApplyTerminalState(AgentTerminalState state, AgentProfile selected)
    {
        _feedback.Text = state.FeedbackMessage;
        if (_refreshButton != null) _refreshButton.IsEnabled = !state.IsBusy;
        if (_launchButton != null) _launchButton.IsEnabled = !state.IsBusy && !state.IsLive;
        if (_agentSelector != null) _agentSelector.IsEnabled = !state.IsBusy && !state.IsLive;
        if (_directoryInput != null) _directoryInput.IsEnabled = !state.IsBusy && !state.IsLive && state.CanEditDirectory;
        if (_watchButton != null) _watchButton.IsEnabled = !state.IsBusy && state.IsLive;
        if (_controlButton != null) _controlButton.IsEnabled = !state.IsBusy && state.IsLive;
        if (_externalButton != null) _externalButton.IsEnabled = !state.IsBusy && state.IsLive;

        UpdateLaunchButton(selected);
    }

    private void UpdateLaunchButton(AgentProfile agent)
    {
        if (_launchButton == null) return;
        _launchButton.Content = $"Start {agent.DisplayName}";
        var accentBrush = MissionControlTheme.AgentAccent(agent.AccentColorHex);
        _launchButton.Background = accentBrush;
        _launchButton.BorderBrush = accentBrush;
        _launchButton.Foreground = Brushes.White;
        _launchButton.FontWeight = FontWeights.Bold;
        _launchButton.FontSize = 13;
        _launchButton.Icon = new SymbolIcon
        {
            Symbol = SymbolRegular.Play20,
            FontSize = 16,
            Foreground = Brushes.White,
            Margin = new Thickness(0, 0, 8, 0)
        };
    }

    private static UIElement BuildAgentItemContent(AgentProfile agent)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2) };
        var dot = new Border
        {
            Width = 10,
            Height = 10,
            CornerRadius = new CornerRadius(5),
            Background = MissionControlTheme.AgentAccent(agent.AccentColorHex),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var name = new TextBlock
        {
            Text = agent.DisplayName,
            FontWeight = FontWeights.SemiBold,
            Foreground = MissionControlTheme.TextPrimary,
            VerticalAlignment = VerticalAlignment.Center
        };
        var sub = new TextBlock
        {
            Text = " · " + agent.Subtitle,
            FontSize = 11.5,
            Foreground = MissionControlTheme.TextMuted,
            VerticalAlignment = VerticalAlignment.Center
        };
        panel.Children.Add(dot);
        panel.Children.Add(name);
        panel.Children.Add(sub);
        return panel;
    }

    private Button LockButton(bool locked, Func<bool, bool> change)
    {
        var button = ActionButton(locked ? "Unlock position" : "Lock position", () => { },
            locked ? SymbolRegular.LockClosed20 : SymbolRegular.LockOpen20);
        button.Click += (_, _) =>
        {
            if (!change(!locked)) { _feedback.Text = "Could not save mission position lock."; return; }
            locked = !locked;
            button.Content = locked ? "Unlock position" : "Lock position";
            button.Icon = new SymbolIcon
            {
                Symbol = locked ? SymbolRegular.LockClosed20 : SymbolRegular.LockOpen20,
                FontSize = 14,
                Foreground = MissionControlTheme.TextMuted
            };
        };
        return button;
    }

    internal static string MissionName(ZoneView mission) =>
        mission.Name.StartsWith("AI Mission Control: ", StringComparison.Ordinal) ? mission.Name[20..] : mission.Name;

    private static Button ActionButton(string text, Action action, SymbolRegular? symbol = null, ControlAppearance appearance = ControlAppearance.Secondary)
    {
        var button = new Button
        {
            Content = text,
            Appearance = appearance,
            Margin = new Thickness(0, 4, 6, 4),
            Padding = new Thickness(12, 6, 12, 6),
            FontSize = 12
        };
        if (symbol.HasValue)
        {
            button.Icon = new SymbolIcon { Symbol = symbol.Value, FontSize = 14, Margin = new Thickness(0, 0, 6, 0) };
        }
        button.Click += (_, _) => action();
        return button;
    }

    private static Border CreateCard(UIElement content, Thickness? margin = null, Thickness? padding = null) => new()
    {
        Background = MissionControlTheme.CardBackground,
        BorderBrush = MissionControlTheme.CardBorder,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
        Padding = padding ?? new Thickness(14, 12, 14, 12),
        Margin = margin ?? new Thickness(0, 0, 0, 10),
        Child = content
    };

    private static FrameworkElement SectionTitle(string title, string? subtitle = null)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        panel.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = MissionControlTheme.TextSecondary
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            panel.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11.5,
                Foreground = MissionControlTheme.TextMuted,
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }
        return panel;
    }
}

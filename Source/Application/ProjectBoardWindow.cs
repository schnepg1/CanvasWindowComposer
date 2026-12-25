using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace CanvasDesktop.Hosting;

/// <summary>An owned, detached-view project board. Execution-owned Running cards remain read-only.</summary>
internal sealed class ProjectBoardWindow : Window
{
    private static readonly KanbanTaskStatus[] StandardColumns =
    {
        KanbanTaskStatus.Backlog,
        KanbanTaskStatus.Ready,
        KanbanTaskStatus.Running,
        KanbanTaskStatus.Review,
        KanbanTaskStatus.Done,
        KanbanTaskStatus.Blocked
    };

    private readonly Guid _projectId;
    private readonly IKanbanCommands _commands;
    private readonly IZoneCommands _zones;
    private readonly Func<Window, bool?>? _showCanvasModal;
    private readonly TextBlock _projectTitle = new() { FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _counts = new() { Foreground = ZoneTheme.Brush("#A8B6C9"), Margin = new Thickness(0, 5, 0, 0) };
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Foreground = ZoneTheme.Brush("#FCA5A5"), Margin = new Thickness(20, 8, 20, 0) };
    private readonly StackPanel _columns = new() { Orientation = Orientation.Horizontal };
    private readonly Dictionary<Guid, Button> _cards = new();
    private readonly Button _newTask;
    private readonly CheckBox _showArchived;
    private bool _closed;
    private bool _readOnly;
    private Guid? _selectedTaskId;

    public ProjectBoardWindow(IZoneCommands zones, IKanbanCommands commands, Guid projectId,
        bool showArchived = false, Func<Window, bool?>? showCanvasModal = null)
    {
        _zones = zones ?? throw new ArgumentNullException(nameof(zones));
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _projectId = projectId;
        _showCanvasModal = showCanvasModal;

        Width = 1180;
        Height = 720;
        MinWidth = 900;
        MinHeight = 560;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ZoneTheme.Apply(this);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new Border { Background = ZoneTheme.Brush("#151F30"), Padding = new Thickness(20, 16, 20, 12) };
        var headerLayout = new DockPanel { LastChildFill = false };
        var heading = new StackPanel();
        heading.Children.Add(_projectTitle);
        heading.Children.Add(_counts);
        DockPanel.SetDock(heading, Dock.Left);
        headerLayout.Children.Add(heading);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(actions, Dock.Right);
        _newTask = ZoneTheme.Button("New task", OpenNewTask);
        _newTask.Name = "NewTask";
        _newTask.Margin = new Thickness(8, 0, 0, 0);
        System.Windows.Automation.AutomationProperties.SetName(_newTask, "New task");
        actions.Children.Add(_newTask);
        _showArchived = new CheckBox
        {
            Name = "ShowArchived",
            IsChecked = showArchived,
            Content = "Show archived",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(18, 0, 8, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(_showArchived, "Show archived tasks");
        _showArchived.Checked += (_, _) => Refresh();
        _showArchived.Unchecked += (_, _) => Refresh();
        actions.Children.Add(_showArchived);
        var close = ZoneTheme.Button("Close", Close);
        close.Margin = new Thickness(8, 0, 0, 0);
        actions.Children.Add(close);
        headerLayout.Children.Add(actions);
        header.Child = headerLayout;
        root.Children.Add(header);

        var note = new TextBlock
        {
            Text = "Focus a task and press Ctrl+↑ or Ctrl+↓ to change its position. " +
                "Canvas does not start agents in this phase. Moving a task to Review records work completed outside Canvas.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = ZoneTheme.Brush("#A8B6C9"),
            Margin = new Thickness(20, 12, 20, 0)
        };
        Grid.SetRow(note, 1);
        root.Children.Add(note);
        Grid.SetRow(_message, 2);
        root.Children.Add(_message);

        var scroller = new ScrollViewer
        {
            Name = "BoardColumns",
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(14, 16, 14, 18),
            Content = _columns
        };
        System.Windows.Automation.AutomationProperties.SetName(scroller, "Project board columns");
        Grid.SetRow(scroller, 3);
        root.Children.Add(scroller);
        Content = root;

        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.Escape)
            {
                Close();
                args.Handled = true;
            }
        };
        _commands.Changed += Refresh;
        _zones.Changed += Refresh;
        Closed += (_, _) =>
        {
            _closed = true;
            _commands.Changed -= Refresh;
            _zones.Changed -= Refresh;
        };
        Refresh();
    }

    private void Refresh()
    {
        if (_closed) return;
        var project = _zones.Items.FirstOrDefault(zone => zone.Id == _projectId);
        _readOnly = project == null || project.IsMission || project.IsTemporaryArea;
        _newTask.IsEnabled = !_readOnly;
        _projectTitle.Text = project?.Name ?? "Project unavailable";
        Title = _projectTitle.Text + " · Project board · Canvas";
        _message.Text = _readOnly
            ? "This project is unavailable on the active desktop or is not a regular project. The board is read-only; close it and reopen it from Projects."
            : "";

        var board = _readOnly ? null : _commands.GetBoard(_projectId);
        var tasks = board?.Tasks ?? Array.Empty<KanbanTaskView>();
        int archived = tasks.Count(task => task.Status == KanbanTaskStatus.Archived);
        _counts.Text = $"{tasks.Count - archived} active {(tasks.Count - archived == 1 ? "task" : "tasks")} · {archived} archived";

        bool restoreTaskFocus = _columns.IsKeyboardFocusWithin;
        _columns.Children.Clear();
        _cards.Clear();
        var statuses = _showArchived.IsChecked == true ? StandardColumns.Append(KanbanTaskStatus.Archived) : StandardColumns;
        foreach (var status in statuses) _columns.Children.Add(BuildColumn(status, tasks));
        if (restoreTaskFocus && _selectedTaskId is { } selected && _cards.TryGetValue(selected, out var card))
        {
            // The new column's ScrollViewer must realize its presenter before the button can receive focus.
            _columns.UpdateLayout();
            card.Focus();
            card.BringIntoView();
        }
    }

    private FrameworkElement BuildColumn(KanbanTaskStatus status, IReadOnlyList<KanbanTaskView> tasks)
    {
        var columnTasks = tasks.Where(task => task.Status == status).ToArray();
        var border = new Border
        {
            Name = "KanbanColumn_" + status,
            Width = 258,
            Margin = new Thickness(6, 0, 6, 0),
            Padding = new Thickness(10),
            Background = ZoneTheme.Brush("#172234"),
            BorderBrush = ZoneTheme.Brush("#304158"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            VerticalAlignment = VerticalAlignment.Stretch
        };
        System.Windows.Automation.AutomationProperties.SetName(border, status + " column");
        var content = new DockPanel();
        var heading = new TextBlock
        {
            Text = $"{status} · {columnTasks.Length}",
            FontWeight = FontWeights.SemiBold,
            FontSize = 15,
            Margin = new Thickness(2, 0, 2, 10)
        };
        DockPanel.SetDock(heading, Dock.Top);
        content.Children.Add(heading);
        var cards = new StackPanel();
        if (columnTasks.Length == 0)
            cards.Children.Add(new TextBlock
            {
                Text = status == KanbanTaskStatus.Running
                    ? "Reserved for agent execution in a later phase."
                    : "No tasks in this column.",
                Foreground = ZoneTheme.Brush("#8F9FB5"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 4, 2, 12)
            });
        foreach (var task in columnTasks) cards.Children.Add(BuildCard(task));
        content.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = cards
        });
        border.Child = content;
        return border;
    }

    private FrameworkElement BuildCard(KanbanTaskView task)
    {
        var text = new StackPanel();
        text.Children.Add(new TextBlock
        {
            Text = task.Title,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = FontWeights.SemiBold,
            Foreground = ZoneTheme.Brush("#F1F5F9")
        });
        string dependencies = task.DependencyIds.Count == 0 ? "No prerequisites"
            : $"{task.DependencyIds.Count} {(task.DependencyIds.Count == 1 ? "prerequisite" : "prerequisites")}";
        if (task.UnmetDependencyIds.Count > 0)
            dependencies += $" · {task.UnmetDependencyIds.Count} unmet";
        text.Children.Add(new TextBlock
        {
            Text = dependencies,
            Foreground = ZoneTheme.Brush(task.UnmetDependencyIds.Count > 0 ? "#FBBF24" : "#9EACC0"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 7, 0, 0),
            FontSize = 12
        });
        text.Children.Add(new TextBlock
        {
            Text = "Updated " + task.UpdatedAtUtc.ToString("u"),
            Foreground = ZoneTheme.Brush("#7F90A8"),
            Margin = new Thickness(0, 5, 0, 0),
            FontSize = 11
        });
        if (task.Status == KanbanTaskStatus.Running)
            text.Children.Add(new TextBlock
            {
                Text = "Read-only · execution-controlled",
                Foreground = ZoneTheme.Brush("#93C5FD"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 0),
                FontSize = 11
            });

        var card = new Button
        {
            Name = "TaskCard_" + task.Id.ToString("N"),
            Content = text,
            Tag = task.Id,
            Margin = new Thickness(0, 0, 0, 9),
            Padding = new Thickness(12),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = ZoneTheme.Brush("#202D42")
        };
        System.Windows.Automation.AutomationProperties.SetName(card,
            (task.Status == KanbanTaskStatus.Running ? "View read-only running task " : "Edit task ") + task.Title);
        card.Click += (_, _) => OpenTask(task.Id);
        if (task.Status != KanbanTaskStatus.Running)
        {
            System.Windows.Automation.AutomationProperties.SetAcceleratorKey(card, "Ctrl+Up, Ctrl+Down");
            card.PreviewKeyDown += (_, args) =>
            {
                if (Keyboard.Modifiers != ModifierKeys.Control || args.Key is not (Key.Up or Key.Down)) return;
                args.Handled = true;
                MoveWithinColumn(task.Id, args.Key == Key.Up ? -1 : 1);
            };
        }
        _cards[task.Id] = card;
        return card;
    }

    internal void MoveWithinColumn(Guid taskId, int direction)
    {
        if (_closed || _readOnly || !_cards.ContainsKey(taskId)) return;
        var tasks = _commands.GetBoard(_projectId)?.Tasks;
        var task = tasks?.FirstOrDefault(candidate => candidate.Id == taskId);
        if (task == null || task.Status == KanbanTaskStatus.Running) return;
        var column = tasks!.Where(candidate => candidate.Status == task.Status).ToList();
        int destination = column.IndexOf(task) + direction;
        if (destination < 0 || destination >= column.Count) return;
        _selectedTaskId = task.Id;
        var result = _commands.MoveTask(_projectId, task.Id, task.Status, destination);
        if (!result.Success) _message.Text = result.Message;
    }

    private void OpenNewTask() => OpenEditor(null);

    private void OpenTask(Guid taskId)
    {
        _selectedTaskId = taskId;
        OpenEditor(taskId);
    }

    private void OpenEditor(Guid? taskId)
    {
        if (_readOnly) return;
        var board = _commands.GetBoard(_projectId);
        var task = taskId == null ? null : board?.Tasks.FirstOrDefault(candidate => candidate.Id == taskId);
        if (taskId != null && task == null)
        {
            _message.Text = "The selected task no longer exists. Refresh the board and choose another task.";
            return;
        }
        var editor = new ProjectTaskEditorWindow(_commands, _projectId, board, task);
        SetOwner(editor);
        if (_showCanvasModal == null) editor.ShowDialog();
        else _showCanvasModal(editor);
        Refresh();
    }

    private void SetOwner(ProjectTaskEditorWindow editor)
    {
        try { editor.Owner = this; }
        catch (InvalidOperationException)
        {
            var owner = new WindowInteropHelper(this).Handle;
            if (owner != IntPtr.Zero) new WindowInteropHelper(editor).Owner = owner;
        }
    }
}

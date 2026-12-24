using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CanvasDesktop.Hosting;

/// <summary>Creates or edits one task through commands; no mutable Workspace model enters this dialog.</summary>
internal sealed class ProjectTaskEditorWindow : Window
{
    private sealed record StatusChoice(KanbanTaskStatus Status, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly IKanbanCommands _commands;
    private readonly Guid _projectId;
    private readonly KanbanTaskView? _task;
    private readonly TextBox _title = new() { Name = "TaskTitle", MaxLength = KanbanRules.MaximumTitleLength };
    private readonly TextBox _description = new()
    {
        Name = "TaskDescription",
        MaxLength = KanbanRules.MaximumDescriptionLength,
        AcceptsReturn = true,
        AcceptsTab = true,
        TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        MinHeight = 130
    };
    private readonly ComboBox _status = new() { Name = "TaskStatus" };
    private readonly Dictionary<Guid, CheckBox> _dependencies = new();
    private readonly Button _save;
    private readonly Button _delete;
    private readonly TextBlock _message = new()
    {
        Name = "TaskEditorMessage",
        Foreground = ZoneTheme.Brush("#FCA5A5"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 10, 0, 0)
    };

    public ProjectTaskEditorWindow(
        IKanbanCommands commands,
        Guid projectId,
        KanbanBoardView? board,
        KanbanTaskView? task = null,
        KanbanTaskStatus initialStatus = KanbanTaskStatus.Backlog)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _projectId = projectId;
        _task = task;
        if (task != null && board == null) throw new ArgumentException("Editing requires a board snapshot.", nameof(board));

        Title = task == null ? "New project task · Canvas" : "Edit project task · Canvas";
        Width = 680;
        Height = 760;
        MinWidth = 540;
        MinHeight = 520;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ZoneTheme.Apply(this);

        var root = new Grid { Margin = new Thickness(22) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var form = new StackPanel();
        var scroller = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(scroller);

        form.Children.Add(Label("Title"));
        _title.Text = task?.Title ?? "";
        System.Windows.Automation.AutomationProperties.SetName(_title, "Task title");
        form.Children.Add(_title);
        form.Children.Add(Label("Description"));
        _description.Text = task?.Description ?? "";
        System.Windows.Automation.AutomationProperties.SetName(_description, "Task description");
        form.Children.Add(_description);
        form.Children.Add(Label("Status"));
        PopulateStatuses(task, initialStatus);
        System.Windows.Automation.AutomationProperties.SetName(_status, "Task status");
        form.Children.Add(_status);
        form.Children.Add(new TextBlock
        {
            Text = "Ready → Review records work completed outside Canvas; it does not represent an agent completion.",
            Foreground = ZoneTheme.Brush("#9EACC0"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 7, 0, 0),
            FontSize = 12
        });

        form.Children.Add(Label("Prerequisites"));
        var dependencyList = new StackPanel();
        var dependencyScroller = new ScrollViewer
        {
            Name = "TaskDependencies",
            MaxHeight = 210,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = dependencyList
        };
        System.Windows.Automation.AutomationProperties.SetName(dependencyScroller, "Task prerequisites");
        foreach (var candidate in (board?.Tasks ?? Array.Empty<KanbanTaskView>())
                     .Where(candidate => candidate.Id != task?.Id)
                     .OrderBy(candidate => candidate.Title, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(candidate => candidate.Id))
        {
            var checkbox = new CheckBox
            {
                Name = "TaskDependency_" + candidate.Id.ToString("N"),
                Tag = candidate.Id,
                IsChecked = task?.DependencyIds.Contains(candidate.Id) == true,
                Margin = new Thickness(0, 3, 0, 3),
                Content = new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = candidate.Title, TextWrapping = TextWrapping.Wrap },
                        new TextBlock
                        {
                            Text = "Current status: " + candidate.Status,
                            Foreground = ZoneTheme.Brush("#9EACC0"),
                            FontSize = 11
                        }
                    }
                }
            };
            System.Windows.Automation.AutomationProperties.SetName(checkbox,
                $"Prerequisite {candidate.Title}, current status {candidate.Status}");
            _dependencies.Add(candidate.Id, checkbox);
            dependencyList.Children.Add(checkbox);
        }
        if (_dependencies.Count == 0)
            dependencyList.Children.Add(new TextBlock
            {
                Text = "No other tasks are available as prerequisites.",
                Foreground = ZoneTheme.Brush("#9EACC0"),
                TextWrapping = TextWrapping.Wrap
            });
        form.Children.Add(dependencyScroller);

        bool running = task?.Status == KanbanTaskStatus.Running;
        if (running)
        {
            _title.IsReadOnly = true;
            _description.IsReadOnly = true;
            _status.IsEnabled = false;
            foreach (var dependency in _dependencies.Values) dependency.IsEnabled = false;
            form.Children.Add(new TextBlock
            {
                Text = "Running is reserved for execution control. This record is read-only; no live agent is implied.",
                Foreground = ZoneTheme.Brush("#93C5FD"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 14, 0, 0)
            });
        }

        var footer = new StackPanel();
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);
        footer.Children.Add(_message);
        var actions = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _save = ZoneTheme.Button("Save", Save);
        _save.Name = "Save";
        _save.IsDefault = true;
        _save.IsEnabled = !running;
        _save.Margin = new Thickness(0, 0, 5, 0);
        actions.Children.Add(_save);
        _delete = ZoneTheme.Button("Delete", Delete);
        _delete.Name = "Delete";
        _delete.Margin = new Thickness(5, 0, 5, 0);
        _delete.Visibility = task == null ? Visibility.Collapsed : Visibility.Visible;
        _delete.IsEnabled = !running;
        Grid.SetColumn(_delete, 1);
        actions.Children.Add(_delete);
        var cancel = ZoneTheme.Button("Cancel", () => CloseEditor(false));
        cancel.Name = "Cancel";
        cancel.IsCancel = true;
        cancel.Margin = new Thickness(5, 0, 0, 0);
        Grid.SetColumn(cancel, 2);
        actions.Children.Add(cancel);
        footer.Children.Add(actions);
        Content = root;
        Loaded += (_, _) => { if (!running) { _title.Focus(); _title.SelectAll(); } };
    }

    internal KanbanResult? LastResult { get; private set; }
    internal Guid CreatedTaskId { get; private set; }
    internal Func<string, bool>? ConfirmDelete { get; set; }

    private void PopulateStatuses(KanbanTaskView? task, KanbanTaskStatus initialStatus)
    {
        var current = task?.Status ?? initialStatus;
        var choices = task == null
            ? Enum.GetValues<KanbanTaskStatus>().Where(status => status != KanbanTaskStatus.Running)
            : KanbanRules.AllowedTransitions(current).Prepend(current);
        var items = choices.Select(status => new StatusChoice(status,
            status + (task != null && status == current ? " (current)" : ""))).ToArray();
        _status.ItemsSource = items;
        _status.SelectedItem = items.FirstOrDefault(item => item.Status == current) ?? items[0];
        _status.IsEnabled = current != KanbanTaskStatus.Running;
    }

    private void Save()
    {
        if (_task?.Status == KanbanTaskStatus.Running) return;
        if (string.IsNullOrWhiteSpace(_title.Text) || _title.Text.Trim().Length > KanbanRules.MaximumTitleLength)
        {
            _message.Text = "Enter a task title between 1 and 200 characters after trimming.";
            return;
        }
        if (_description.Text.Length > KanbanRules.MaximumDescriptionLength)
        {
            _message.Text = "Task descriptions cannot exceed 32,000 characters.";
            return;
        }
        var draft = new KanbanTaskDraft(
            _title.Text,
            _description.Text,
            _dependencies.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToArray());
        var target = ((StatusChoice)_status.SelectedItem).Status;
        if (_task == null && CreatedTaskId == Guid.Empty)
        {
            LastResult = _commands.CreateTaskAtStatus(_projectId, draft, target, out var taskId);
            CreatedTaskId = taskId;
        }
        else
        {
            // A failed create save already accepted the task in memory; retry that same aggregate.
            var taskId = _task?.Id ?? CreatedTaskId;
            LastResult = _commands.UpdateTask(_projectId, taskId, draft, target);
        }
        if (!LastResult.Success)
        {
            _message.Text = LastResult.Message ?? "The task could not be saved.";
            return;
        }
        CloseEditor(true);
    }

    private void Delete()
    {
        if (_task == null || _task.Status == KanbanTaskStatus.Running) return;
        bool confirmed = ConfirmDelete?.Invoke(_task.Title) ?? System.Windows.MessageBox.Show(this,
            $"Delete the task ‘{_task.Title}’? This cannot be undone. Archive it instead if other tasks depend on it.",
            "Delete project task",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning) == MessageBoxResult.Yes;
        if (!confirmed) return;
        LastResult = _commands.DeleteTask(_projectId, _task.Id);
        if (!LastResult.Success)
        {
            _message.Text = LastResult.Error == KanbanError.TaskReferenced
                ? (LastResult.Message ?? "Another task depends on this task.") + " Archive the task instead."
                : LastResult.Message ?? "The task could not be deleted.";
            return;
        }
        CloseEditor(true);
    }

    private void CloseEditor(bool result)
    {
        if (IsVisible) DialogResult = result;
        else Close();
    }

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        FontWeight = FontWeights.SemiBold,
        Foreground = ZoneTheme.Brush("#B8C4D4"),
        Margin = new Thickness(0, 14, 0, 6)
    };
}

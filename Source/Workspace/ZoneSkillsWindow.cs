using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static CanvasDesktop.Workspace.ZoneTheme;

namespace CanvasDesktop.Workspace;

/// <summary>Assigns library skills to a Project or Mission zone and toggles project-skill inheritance.</summary>
internal sealed class ZoneSkillsWindow : Window
{
    private readonly IZoneCommands _zones;
    private readonly Guid _zoneId;
    private readonly SkillLibraryService _library;
    private readonly Func<string?> _status;
    private readonly bool _isMission;
    private readonly HashSet<string> _selected;
    private readonly TextBox _filter = new() { Name = "ZoneSkillFilter" };
    private readonly StackPanel _skills = new();
    private readonly CheckBox _ignoreProjectSkills;
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly Button _apply;

    public ZoneSkillsWindow(IZoneCommands zones, ZoneView zone, SkillLibraryService library, Func<string?> status)
    {
        _zones = zones;
        _zoneId = zone.Id;
        _library = library;
        _status = status;
        _isMission = zone.IsMission;
        _selected = new HashSet<string>(zone.SkillIds ?? [], StringComparer.OrdinalIgnoreCase);

        Title = "Skills · " + zone.Name;
        Width = 480;
        Height = 580;
        MinWidth = 360;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ZoneTheme.Apply(this);

        var root = new DockPanel { Margin = new Thickness(24) };
        Content = root;

        var header = new StackPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        header.Children.Add(new TextBlock
        {
            Text = _isMission ? "Team skills" : "Project skills",
            FontSize = 24,
            FontWeight = FontWeights.SemiBold
        });
        header.Children.Add(new TextBlock
        {
            Text = _isMission
                ? "Skills assigned to this team are inherited by all agent cards in the mission."
                : "Skills assigned to this project are inherited by all teams and agent cards inside it.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush("#A7B3C9"),
            Margin = new Thickness(0, 8, 0, 14)
        });
        header.Children.Add(new TextBlock { Text = "Filter skills", Margin = new Thickness(0, 0, 0, 6) });
        header.Children.Add(_filter);
        System.Windows.Automation.AutomationProperties.SetName(_filter, "Filter skills");
        _filter.TextChanged += (_, _) => Refresh();

        var footer = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        _ignoreProjectSkills = new CheckBox
        {
            Content = "Ignore project skills for this team",
            IsChecked = zone.IgnoreProjectSkills,
            Visibility = _isMission ? Visibility.Visible : Visibility.Collapsed,
            Margin = new Thickness(0, 0, 0, 10)
        };
        footer.Children.Add(_ignoreProjectSkills);

        _message.Foreground = Brush("#A7B3C9");
        footer.Children.Add(_message);
        _apply = Button("Save skills", Save);
        footer.Children.Add(_apply);
        footer.Children.Add(Button("Cancel", Close));

        root.Children.Add(new ScrollViewer
        {
            Content = _skills,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 12, 0, 0)
        });

        _zones.Changed += Refresh;
        _library.Changed += OnLibraryChanged;
        Closed += (_, _) =>
        {
            _zones.Changed -= Refresh;
            _library.Changed -= OnLibraryChanged;
        };
        Refresh();
    }

    private void OnLibraryChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke((Action)Refresh);
            return;
        }
        Refresh();
    }

    private void Refresh()
    {
        bool exists = _zones.Items.Any(z => z.Id == _zoneId);
        _apply.IsEnabled = exists;
        _skills.Children.Clear();

        var librarySkills = _library.Skills;
        var knownIds = new HashSet<string>(librarySkills.Select(s => s.Id), StringComparer.OrdinalIgnoreCase);
        string query = _filter.Text.Trim();

        foreach (string missingId in _selected.Where(id => !knownIds.Contains(id)).OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList())
        {
            if (query.Length > 0 && !missingId.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;
            AddSkillCheckBox(missingId, $"{missingId} (missing from library)", null);
        }

        foreach (var skill in librarySkills.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (query.Length > 0
                && !skill.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !skill.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
                && !skill.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            AddSkillCheckBox(skill.Id, skill.Name, skill.Description);
        }

        _message.Text = !exists
            ? "This area is no longer available on the active desktop. Close this window to continue."
            : librarySkills.Count == 0
                ? "No skills in library yet."
                : $"{_selected.Count} skill(s) selected.";
    }

    private void AddSkillCheckBox(string id, string label, string? description)
    {
        var checkbox = new CheckBox
        {
            Content = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
            ToolTip = string.IsNullOrWhiteSpace(description) ? id : description,
            Tag = id,
            IsChecked = _selected.Contains(id),
            Margin = new Thickness(4, 8, 4, 8)
        };
        System.Windows.Automation.AutomationProperties.SetName(checkbox, label);
        checkbox.Checked += (_, _) => _selected.Add(id);
        checkbox.Unchecked += (_, _) => _selected.Remove(id);
        _skills.Children.Add(checkbox);
    }

    private void Save()
    {
        if (_zones.SetSkills(_zoneId, _selected.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray(),
                _isMission && _ignoreProjectSkills.IsChecked == true))
        {
            Close();
        }
        else
        {
            _message.Text = _status() ?? "Skills could not be saved. Check that the area still exists on this desktop.";
        }
    }
}

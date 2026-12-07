using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace CanvasDesktop.Hosting;

internal static partial class WorkspaceInteractionDialogs
{
    private static Window Create(IntPtr owner, string title, double width, double height)
    {
        var window = new Window { Title = title, Width = width, Height = height,
            MinWidth = 400, MinHeight = 240, ShowInTaskbar = false,
            WindowStartupLocation = owner == IntPtr.Zero ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner };
        ZoneTheme.Apply(window);
        new WindowInteropHelper(window).Owner = owner;
        return window;
    }

    public static void NamePlace(IntPtr owner, IWorkspaceCommands workspace, Guid id)
        => CreateNamePlace(owner, workspace, id).ShowDialog();

    internal static Window CreateNamePlace(IntPtr owner, IWorkspaceCommands workspace, Guid id)
        => CreateNameDialog(owner, "Rename saved window", "Saved place name",
            "Choose a name, or leave blank to follow the application's window title.",
            workspace.Items.FirstOrDefault(i => i.Id == id)?.Name ?? "", 200,
            name => workspace.SetName(id, name));

    internal static Window CreateNameDialog(IntPtr owner, string title, string fieldLabel,
        string hint, string currentName, int maxLength, Action<string> saveName)
    {
        var dialog = Create(owner, title, 520, 280);
        var root = new StackPanel { Margin = new Thickness(24) }; dialog.Content = root;
        root.Children.Add(new TextBlock { Text = hint,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        var name = new TextBox { MaxLength = maxLength, Text = currentName };
        System.Windows.Automation.AutomationProperties.SetName(name, fieldLabel);
        root.Children.Add(name);
        var actions = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 12, 0, 0) };
        var save = ZoneTheme.Button("Save", () => dialog.DialogResult = true); save.IsDefault = true;
        var cancel = ZoneTheme.Button("Cancel", () => dialog.DialogResult = false); cancel.IsCancel = true;
        save.Margin = new Thickness(0, 0, 6, 0); cancel.Margin = new Thickness(6, 0, 0, 0);
        actions.Children.Add(save); actions.Children.Add(cancel); root.Children.Add(actions);
        dialog.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        dialog.Closed += (_, _) => { if (dialog.DialogResult == true) saveName(name.Text); };
        return dialog;
    }

    public static void ChooseChromeProfile(IntPtr owner, IWorkspaceCommands workspace, Guid id)
        => CreateChromeProfile(owner, workspace, id).ShowDialog();

    internal static Window CreateChromeProfile(IntPtr owner, IWorkspaceCommands workspace, Guid id,
        System.Collections.Generic.IReadOnlyList<ChromeProfileChoice>? profiles = null)
    {
        var item = workspace.Items.First(i => i.Id == id);
        var dialog = Create(owner, "Chrome profile", 600, 430);
        var root = new StackPanel { Margin = new Thickness(24) };
        dialog.Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(new TextBlock { Text = "Choose the profile this saved window opens with. Choosing another profile leaves any current browser window open.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
        var choices = new System.Collections.Generic.List<ChromeProfileChoice>
            { new("", "Use Chrome's default selection") };
        choices.AddRange(profiles ?? ChromeProfiles.Get(item.ExecutablePath, refresh: true));
        if (item.ChromeProfilePath.Length > 0 && !choices.Any(p => string.Equals(p.Path, item.ChromeProfilePath, StringComparison.OrdinalIgnoreCase)))
            choices.Add(new(item.ChromeProfilePath, "Saved profile"));
        var list = new ComboBox { ItemsSource = choices, DisplayMemberPath = nameof(ChromeProfileChoice.Description),
            SelectedItem = choices.FirstOrDefault(p => string.Equals(p.Path, item.ChromeProfilePath, StringComparison.OrdinalIgnoreCase)) ?? choices[0] };
        System.Windows.Automation.AutomationProperties.SetName(list, "Chrome profile");
        root.Children.Add(list);
        var path = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 12) };
        void ShowPath() => path.Text = (list.SelectedItem as ChromeProfileChoice)?.Path ?? "";
        list.SelectionChanged += (_, _) => ShowPath(); ShowPath(); root.Children.Add(path);
        root.Children.Add(ZoneTheme.Button("Choose profile folder…", () =>
        {
            var picker = new Microsoft.Win32.OpenFolderDialog { Title = "Select the Chrome profile folder containing Preferences" };
            if (picker.ShowDialog(dialog) != true) return;
            string selected = picker.FolderName;
            if (!ChromeProfiles.ValidPath(selected) || !System.IO.File.Exists(System.IO.Path.Combine(selected, "Preferences")))
            { path.Text = "Choose an existing profile folder, such as Default or Profile 1, containing the Preferences file."; return; }
            var choice = choices.FirstOrDefault(p => string.Equals(p.Path, selected, StringComparison.OrdinalIgnoreCase));
            if (choice == null)
            {
                choice = ChromeProfiles.Read(System.IO.Path.GetDirectoryName(selected)!).FirstOrDefault(p => string.Equals(p.Path, selected, StringComparison.OrdinalIgnoreCase))
                    ?? new(selected, System.IO.Path.GetFileName(selected));
                choices.Add(choice); list.Items.Refresh();
            }
            list.SelectedItem = choice;
        }));
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0),
            Text = choices.Count == 1 ? "No profiles found. Open Chrome once, or choose the profile folder shown at chrome://version." : "" };
        root.Children.Add(status);
        var actions = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 12, 0, 0) };
        var save = ZoneTheme.Button("Save", () =>
        {
            if (list.SelectedItem is not ChromeProfileChoice choice) return;
            if (workspace.SetChromeProfile(id, choice.Path)) dialog.DialogResult = true;
            else status.Text = workspace.Status ?? "Could not change the profile. Wait for any pending launch to finish, then try again.";
        }); save.IsDefault = true;
        var cancel = ZoneTheme.Button("Cancel", () => dialog.DialogResult = false); cancel.IsCancel = true;
        save.Margin = new Thickness(0, 0, 6, 0); cancel.Margin = new Thickness(6, 0, 0, 0);
        actions.Children.Add(save); actions.Children.Add(cancel); root.Children.Add(actions);
        return dialog;
    }

    public static void LinkWindow(IntPtr owner, IWorkspaceCommands workspace, Guid id)
        => CreateLinkWindow(owner, workspace, id).ShowDialog();

    internal static Window CreateLinkWindow(IntPtr owner, IWorkspaceCommands workspace, Guid id)
    {
        var dialog = Create(owner, "Link an open window", 700, 420);
        var root = new DockPanel { Margin = new Thickness(24) }; dialog.Content = root;
        var hint = new TextBlock { Text = "Select the window to move to this saved place. Only unbound or temporary windows of the same application and compatible browser profile on this desktop are listed. Windows already linked to another saved place cannot be linked twice.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) };
        DockPanel.SetDock(hint, Dock.Top); root.Children.Add(hint);
        var footer = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var candidates = workspace.LinkCandidates(id);
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap,
            Text = candidates.Count == 0 ? workspace.LinkCandidateHint(id) ?? "No eligible windows. Open the application, then refresh." : "" };
        footer.Children.Add(status);
        var list = new ListBox { ItemsSource = candidates, DisplayMemberPath = nameof(WorkspaceLinkCandidate.Description) };
        System.Windows.Automation.AutomationProperties.SetName(list, "Eligible open windows");
        var actions = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3 };
        var link = ZoneTheme.Button("Link selected window", () =>
        {
            if (list.SelectedItem is not WorkspaceLinkCandidate candidate) return;
            if (workspace.LinkWindow(id, candidate.Token)) dialog.DialogResult = true;
            else if (workspace.Status == WorkspaceService.PlacementRetryMessage)
                status.Text = workspace.Status;
            else
            {
                status.Text = "That window is no longer available. Choose another window or try again.";
                list.ItemsSource = workspace.LinkCandidates(id);
                list.SelectedIndex = -1;
            }
        });
        link.IsDefault = true; link.IsEnabled = false;
        list.SelectionChanged += (_, _) => link.IsEnabled = list.SelectedItem != null;
        var cancel = ZoneTheme.Button("Cancel", () => dialog.DialogResult = false); cancel.IsCancel = true;
        var refresh = ZoneTheme.Button("Refresh windows", () =>
        {
            var updated = workspace.LinkCandidates(id);
            list.ItemsSource = updated; list.SelectedIndex = -1;
            status.Text = updated.Count == 0 ? workspace.LinkCandidateHint(id) ?? "No eligible windows. Open the application, then refresh." : "";
        });
        link.Margin = new Thickness(0, 4, 6, 0); cancel.Margin = new Thickness(6, 4, 0, 0);
        actions.Children.Add(link); actions.Children.Add(refresh); actions.Children.Add(cancel); footer.Children.Add(actions);
        root.Children.Add(list);
        return dialog;
    }

    public static ZoneDeleteMode? PromptDeleteArea(IntPtr owner, string areaName)
    {
        var dialog = CreateDeleteAreaDialog(owner, areaName, out var getResult);
        if (dialog.ShowDialog() == true) return getResult();
        return null;
    }

    internal static Window CreateDeleteAreaDialog(IntPtr owner, string areaName, out Func<ZoneDeleteMode> getResult)
    {
        var dialog = Create(owner, "Delete area", 500, 320);
        var root = new StackPanel { Margin = new Thickness(24) };
        dialog.Content = root;

        root.Children.Add(new TextBlock
        {
            Text = $"Delete the project area ‘{areaName}’?",
            FontWeight = FontWeights.SemiBold,
            FontSize = 16,
            Foreground = ZoneTheme.Brush("#F1F5F9"),
            Margin = new Thickness(0, 0, 0, 8),
            TextWrapping = TextWrapping.Wrap
        });

        root.Children.Add(new TextBlock
        {
            Text = "Choose whether to remove only the area boundary or delete all contents inside it:",
            Foreground = ZoneTheme.Brush("#94A3B8"),
            Margin = new Thickness(0, 0, 0, 16),
            TextWrapping = TextWrapping.Wrap
        });

        var borderOnlyRadio = new RadioButton
        {
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "Delete zone border only", FontWeight = FontWeights.Medium, Foreground = ZoneTheme.Brush("#F1F5F9") },
                    new TextBlock { Text = "Delete the project board and all its tasks. Keep all windows, folder placeholders, and notes in place on the canvas.", FontSize = 12, Foreground = ZoneTheme.Brush("#FCA5A5"), Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap }
                }
            },
            GroupName = "DeleteOption",
            IsChecked = true,
            Margin = new Thickness(0, 0, 0, 12)
        };
        System.Windows.Automation.AutomationProperties.SetName(borderOnlyRadio, "Delete zone border only");

        var everythingRadio = new RadioButton
        {
            Content = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = "Delete everything in the zone", FontWeight = FontWeights.Medium, Foreground = ZoneTheme.Brush("#F1F5F9") },
                    new TextBlock { Text = "Delete the area border, project board and all its tasks, and all windows, files, and notes inside this zone.", FontSize = 12, Foreground = ZoneTheme.Brush("#FCA5A5"), Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap }
                }
            },
            GroupName = "DeleteOption",
            IsChecked = false,
            Margin = new Thickness(0, 0, 0, 20)
        };
        System.Windows.Automation.AutomationProperties.SetName(everythingRadio, "Delete everything in the zone");

        root.Children.Add(borderOnlyRadio);
        root.Children.Add(everythingRadio);

        var actions = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 8, 0, 0) };
        var confirm = ZoneTheme.Button("Delete", () => dialog.DialogResult = true);
        confirm.IsDefault = true;
        var cancel = ZoneTheme.Button("Cancel", () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        confirm.Margin = new Thickness(0, 0, 6, 0);
        cancel.Margin = new Thickness(6, 0, 0, 0);
        actions.Children.Add(confirm);
        actions.Children.Add(cancel);
        root.Children.Add(actions);

        getResult = () => everythingRadio.IsChecked == true ? ZoneDeleteMode.Everything : ZoneDeleteMode.BorderOnly;
        return dialog;
    }
}

public enum ZoneDeleteMode
{
    BorderOnly,
    Everything
}

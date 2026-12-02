using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;

namespace CanvasDesktop.Workspace;

/// <summary>WPF workspace shell; all actions pass through the existing commands.</summary>
internal sealed class WorkspaceWindow : Window
{
    private readonly IWorkspaceCommands _workspace;
    private readonly TextBox _filter = new();
    private readonly ListBox _items = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12 };
    private readonly TextBlock _selection = new() { TextWrapping = TextWrapping.Wrap, FontSize = 18, FontWeight = FontWeights.SemiBold };
    private readonly StackPanel _actions = new();
    private readonly Button _chromeProfile, _webResource, _fileTarget, _folderTarget;
    private readonly StackPanel _targets = new();
    private readonly Expander _advancedTargets = new() { Header = "Advanced launch settings", Margin = new Thickness(0, 12, 0, 0) };
    private bool _closed, _refreshQueued;

    public WorkspaceWindow(IWorkspaceCommands workspace)
    {
        _workspace = workspace;
        Title = "Saved workspace · Canvas"; Width = 1000; Height = 720; MinWidth = 760; MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ZoneTheme.Apply(this);
        var root = new DockPanel { Margin = new Thickness(24) }; Content = root;
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        header.Children.Add(new TextBlock { Text = "Saved workspace", FontSize = 28, FontWeight = FontWeights.SemiBold });
        header.Children.Add(new TextBlock { Text = "Find a saved place, reopen it or choose what opens at startup.",
            Margin = new Thickness(0, 6, 0, 16), Foreground = ZoneTheme.Brush("#A7B3C9") });
        header.Children.Add(new TextBlock { Text = "Search by name, application or path", FontSize = 12,
            Margin = new Thickness(0, 0, 0, 6), Foreground = ZoneTheme.Brush("#A7B3C9") });
        header.Children.Add(_filter); DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        header.Children.Add(ZoneTheme.Button("Add web resource…", () => WorkspaceInteractionDialogs.WebResourceSettings(OwnerHandle().Handle, workspace)));
        System.Windows.Automation.AutomationProperties.SetName(_filter, "Search saved workspace");
        System.Windows.Automation.AutomationProperties.SetName(_items, "Saved windows");
        _status.Margin = new Thickness(0, 16, 0, 0); _status.Foreground = ZoneTheme.Brush("#A7B3C9");
        DockPanel.SetDock(_status, Dock.Bottom); root.Children.Add(_status);
        var body = new Grid(); root.Children.Add(body);
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        body.Children.Add(_items);
        _items.Margin = new Thickness(0, 0, 20, 0);
        ScrollViewer.SetHorizontalScrollBarVisibility(_items, ScrollBarVisibility.Disabled);
        _items.ItemContainerStyle = (Style)XamlReader.Parse("""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="ListBoxItem">
              <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
              <Setter Property="Padding" Value="6"/>
              <Setter Property="Margin" Value="0,0,0,6"/>
            </Style>
            """);
        _items.ItemTemplate = (DataTemplate)XamlReader.Parse("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
              <Grid Margin="4">
                <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                <CheckBox IsChecked="{Binding OpenOnStartup, Mode=OneWay}" VerticalAlignment="Top"
                          AutomationProperties.Name="Open this saved window on startup"/>
                <StackPanel Grid.Column="1">
                  <TextBlock Text="{Binding Title}" FontSize="15" FontWeight="SemiBold" TextTrimming="CharacterEllipsis"/>
                  <TextBlock Text="{Binding State}" Foreground="#93C5FD" Margin="0,4,0,4"/>
                  <TextBlock Foreground="#A7B3C9" FontSize="12" TextTrimming="CharacterEllipsis">
                    <TextBlock.Style>
                      <Style TargetType="TextBlock">
                        <Setter Property="Text" Value="{Binding DisplayTarget}"/>
                        <Style.Triggers>
                          <DataTrigger Binding="{Binding DisplayTarget}" Value="">
                            <Setter Property="Text" Value="{Binding ExecutablePath}"/>
                          </DataTrigger>
                        </Style.Triggers>
                      </Style>
                    </TextBlock.Style>
                  </TextBlock>
                </StackPanel>
              </Grid>
            </DataTemplate>
            """);
        var detail = new StackPanel();
        var detailScroll = new ScrollViewer { Content = detail, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(detailScroll, 1); body.Children.Add(detailScroll);
        detail.Children.Add(_selection); detail.Children.Add(_actions);
        AddAction("Go to", workspace.FocusItem); AddAction("Open", workspace.Open);
        AddAction("Link open window…", id => WorkspaceDialogs.LinkWindow(OwnerHandle(), workspace, id));
        AddAction("Rename…", id => WorkspaceDialogs.NamePlace(OwnerHandle(), workspace, id));
        _chromeProfile = ZoneTheme.Button("Chrome profile…", () =>
        {
            if (_items.SelectedItem is WorkspaceItemView item)
                WorkspaceInteractionDialogs.ChooseChromeProfile(OwnerHandle().Handle, workspace, item.Id);
        });
        _actions.Children.Add(_chromeProfile);
        _webResource = ZoneTheme.Button("Web resource settings…", () =>
        {
            if (_items.SelectedItem is WorkspaceItemView item)
                WorkspaceInteractionDialogs.WebResourceSettings(OwnerHandle().Handle, workspace, item.Id);
        });
        _actions.Children.Add(_webResource);
        AddAction("Close to placeholder", workspace.CloseToPlaceholder);
        _fileTarget = AddAction("Choose file…", id => WorkspaceDialogs.ChooseTarget(OwnerHandle(), workspace, id, false));
        _folderTarget = AddAction("Choose folder…", id => WorkspaceDialogs.ChooseTarget(OwnerHandle(), workspace, id, true));
        _actions.Children.Remove(_fileTarget); _actions.Children.Remove(_folderTarget);
        _targets.Children.Add(_fileTarget); _targets.Children.Add(_folderTarget);
        _actions.Children.Add(_targets); _actions.Children.Add(_advancedTargets);
        AddAction("Forget saved place", workspace.Forget);
        _items.SelectionChanged += (_, _) => UpdateSelection();
        _items.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is CheckBox box && box.DataContext is WorkspaceItemView item)
                workspace.SetAutoOpen(item.Id, box.IsChecked == true);
        }));
        _items.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is TextBlock && _items.SelectedItem is WorkspaceItemView item) workspace.FocusItem(item.Id);
        };
        _items.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _items.SelectedItem is WorkspaceItemView item)
            { workspace.FocusItem(item.Id); e.Handled = true; }
        };
        _filter.TextChanged += (_, _) => RefreshItems();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        workspace.Changed += OnChanged;
        Closed += (_, _) => { _closed = true; workspace.Changed -= OnChanged; };
        RefreshItems();
    }

    private System.Windows.Forms.IWin32Window OwnerHandle() => new NativeDialogOwner(new WindowInteropHelper(this).Handle);

    private Button AddAction(string text, Action<Guid> command)
    {
        var button = ZoneTheme.Button(text, () => { if (_items.SelectedItem is WorkspaceItemView item) command(item.Id); });
        _actions.Children.Add(button); return button;
    }

    private void OnChanged()
    {
        if (_closed || _refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.BeginInvoke(() => { _refreshQueued = false; if (!_closed) RefreshItems(); });
    }

    private void RefreshItems()
    {
        Guid? selected = (_items.SelectedItem as WorkspaceItemView)?.Id;
        string query = _filter.Text.Trim();
        var items = _workspace.Items.Where(item => !item.Temporary).Where(item => query.Length == 0 ||
            item.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.DisplayTarget.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.BrowserDetails.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            item.ExecutablePath.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
        _items.ItemsSource = items;
        _items.SelectedItem = items.FirstOrDefault(item => item.Id == selected);
        _status.Text = _workspace.Status ?? (items.Length == 0 ? "No saved places match your search." :
            $"{items.Length} saved {(items.Length == 1 ? "place" : "places")} · Checked items open when Canvas starts. Double-click a row to go to it.");
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var selected = _items.SelectedItem as WorkspaceItemView;
        _actions.IsEnabled = selected != null;
        _chromeProfile.Visibility = selected != null && selected.WebResource == null && ChromeProfiles.Supports(selected.ExecutablePath) && !selected.IsFolder
            ? Visibility.Visible : Visibility.Collapsed;
        _chromeProfile.IsEnabled = selected?.State is not "Opening…" and not "Queued";
        var capabilities = selected?.Capabilities ?? default;
        _webResource.Visibility = capabilities.Website ? Visibility.Visible : Visibility.Collapsed;
        _webResource.Content = selected?.WebResource == null ? "Set website URL…" : "Web resource settings…";
        _webResource.IsEnabled = selected?.State is not "Opening…" and not "Queued";
        if (capabilities.AdvancedTargets && _advancedTargets.Content == null)
        { _actions.Children.Remove(_targets); _advancedTargets.Content = _targets; }
        else if (!capabilities.AdvancedTargets && _advancedTargets.Content != null)
        { _advancedTargets.Content = null; _actions.Children.Insert(_actions.Children.IndexOf(_advancedTargets), _targets); }
        _advancedTargets.Visibility = capabilities.AdvancedTargets ? Visibility.Visible : Visibility.Collapsed;
        _fileTarget.Visibility = capabilities.File ? Visibility.Visible : Visibility.Collapsed;
        _folderTarget.Visibility = capabilities.Folder ? Visibility.Visible : Visibility.Collapsed;
        _selection.Text = selected == null ? "Select a saved place" :
            $"{selected.Title}\n\n{selected.Bounds.X:0}, {selected.Bounds.Y:0}" + (selected.WebResource == null ? "" : "\n\n" + selected.DisplayTarget + "\n" + selected.BrowserDetails);
        if (selected?.MissingWebsiteUrl == true) _selection.Text += "\n\nNo website URL saved. Use ‘Set website URL…’ to reopen a specific page.";
        _selection.Margin = new Thickness(0, 0, 0, 12);
    }
}

internal sealed record NativeDialogOwner(IntPtr Handle) : System.Windows.Forms.IWin32Window;


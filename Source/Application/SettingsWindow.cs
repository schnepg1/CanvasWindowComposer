using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using CanvasDesktop.Agent;
using CanvasDesktop.Ai.Guidian;
using CanvasDesktop.Dictation;

namespace CanvasDesktop.Hosting;

/// <summary>Detached edits; opening or cancelling settings never changes resource policy.</summary>
internal sealed class SettingsWindow : Window
{
    private readonly CheckBox _search, _altPan, _zoom, _curve, _fixed, _clip, _parking, _flip, _intro, _reducedMotion, _lowQuality, _taskbar, _navigation, _desktopMomentum, _canvasMomentum;
    private readonly CheckBox _simplifyMovingCards, _asyncDesktopHandoff;
    private readonly CheckBox _dictationAutoStart;
    private readonly TextBox _dictationServerUrl, _dictationLaunchCommand, _dictationWorkingDirectory, _dictationBootTimeout;
    private readonly TextBox? _guidianIssuer;
    private readonly CheckBox? _guidianWidget;
    private readonly GuidianConnectionPanel? _guidianPanel;
    private readonly FlightSettingsControl? _flightSettings;
    private readonly ZoomSettingsControl _zoomSettings;
    internal bool ZoomOnly { get; }
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };

    public SettingsWindow(AppConfig config, Action applied, bool zoomOnly = false)
    {
        ZoomOnly = zoomOnly;
        Title = "Settings · Canvas"; Width = 760; Height = 820; MinWidth = 600; MinHeight = 420;
        if (zoomOnly) { Title = "Zoom settings · Canvas"; Width = 460; Height = 760; MinWidth = 360; }
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ZoneTheme.Apply(this);
        var root = new DockPanel { Margin = new Thickness(24) };
        Content = root;
        var footer = new StackPanel(); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        footer.Children.Add(_status);
        var actions = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(0, 12, 0, 0) };
        var body = new StackPanel();
        var navigation = new StackPanel { Width = 155, Margin = new Thickness(0, 0, 18, 0) };
        if (!zoomOnly)
        {
            DockPanel.SetDock(navigation, Dock.Left);
            root.Children.Add(navigation);
        }
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 12, 0) });
        void Heading(string text)
        {
            var heading = new TextBlock { Text = text, FontSize = 22,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 12) };
            body.Children.Add(heading);
            if (!zoomOnly)
            {
                var button = ZoneTheme.Button(text, () => heading.BringIntoView());
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.Margin = new Thickness(0, 0, 0, 6);
                navigation.Children.Add(button);
            }
        }
        void Hint(string text) => body.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap,
            FontSize = 12, Foreground = ZoneTheme.Brush("#A7B3C9"), Margin = new Thickness(0, 0, 0, 12) });
        CheckBox Option(string text, bool value)
        {
            var box = new CheckBox { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
                IsChecked = value, Margin = new Thickness(0, 0, 0, 14) };
            AutomationProperties.SetName(box, text);
            body.Children.Add(box); return box;
        }
        var preferences = config.Preferences;
        Heading("Interaction");
        _search = Option("Window search · Alt+S", preferences.Search);
        _zoom = Option("Overview shortcut · Alt+Q", preferences.ZoomHotkey);
        _altPan = Option("Pan over windows with Alt+middle-click", preferences.AltPan);
        _curve = Option("Match Windows pointer acceleration when panning", preferences.MouseCurve);
        _desktopMomentum = Option("Desktop pan momentum", preferences.DesktopPanMomentum);
        _canvasMomentum = Option("Canvas pan momentum", preferences.CanvasPanMomentum);
        Hint("Continue gliding after releasing a pan. Turn either off to stop that view on release. Dragging still follows the pointer. Applies immediately. During desktop panning, click to stop, then click again to interact.");
        _asyncDesktopHandoff = Option("Responsive desktop pan handoff · Experimental", preferences.AsyncDesktopHandoff);
        Hint("Keeps Canvas responsive while Windows places eligible windows after a desktop pan. Turn off to return to the standard handoff.");
        _fixed = Option("Show pinned and fullscreen windows while panning", preferences.ScreenFixedWindows);
        _navigation = Option("Animate navigation to apps selected with Alt+Tab or the taskbar", preferences.AnimateWindowNavigation);
        Hint("Stays in Canvas view at the current zoom. Turn off for an immediate jump with less rendering work.");
        _flightSettings = new FlightSettingsControl(preferences);
        _flightSettings.IsEnabled = preferences.AnimateWindowNavigation;
        _navigation.Checked += (_, _) => _flightSettings.IsEnabled = true;
        _navigation.Unchecked += (_, _) => _flightSettings.IsEnabled = false;
        body.Children.Add(_flightSettings);
        Hint("Shortcut changes take effect after restarting Canvas.");
        Heading("Window resources");
        _clip = Option("Clip windows outside the desktop", preferences.ClipOffscreen);
        Hint("Clipping may affect application previews. It does not guarantee that applications stop rendering.");
        _parking = Option("Automatically minimize off-screen windows · Experimental", preferences.AutomaticMinimization);
        Hint("Canvas captures a preview first and restores eligible windows as you approach. Application compatibility testing is still in progress.");
        Heading("Startup");
        _intro = Option("Show the cinematic canvas intro at startup", preferences.StartupIntro);
        _reducedMotion = Option("Reduce startup motion · use a short title fade", preferences.ReducedIntroMotion);
        Hint("Click, scroll, or press any key to skip. Windows animation preferences are respected.");
        Heading("Rendering");
        _taskbar = Option("Show Windows taskbar in canvas view", preferences.ShowTaskbarInCanvas);
        Hint("Keeps the taskbar visible and clickable while panning and zooming. Applies immediately. Turn off auto-hide in Windows taskbar settings to keep it visible permanently.");
        _lowQuality = Option("Low quality mode", preferences.LowQualityMode);
        Hint("Uses a simple grid and cached previews or title cards while panning, zooming or dragging windows. Live previews return after movement stops. Applies immediately.");
        _simplifyMovingCards = Option("Show plain rectangles for distant windows during motion", preferences.SimplifyWindowCardsDuringMotion);
        Hint("Hides window images, icons and titles on distant or tiny cards while the camera moves. Optional for slower PCs. Applies immediately.");
        _flip = Option("Use flip-model presentation · Experimental", preferences.FlipRendering);
        Hint("Requires a restart. Keep off if overview previews or minimap opacity render incorrectly. Canvas uses the compatibility renderer if initialization fails.");
        Heading("Dictation");
        body.Children.Add(new TextBlock
        {
            Text = "Local transcription server URL",
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(0, 0, 0, 4)
        });
        _dictationServerUrl = new TextBox
        {
            Text = preferences.DictationServerUrl,
            Background = ZoneTheme.Brush("#131B27"),
            Foreground = ZoneTheme.Brush("#E2E8F0"),
            BorderBrush = ZoneTheme.Brush("#2D3B4E"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 6)
        };
        AutomationProperties.SetName(_dictationServerUrl, "Local transcription server URL");
        body.Children.Add(_dictationServerUrl);
        Hint($"Address of your local headless speech-to-text server used by the canvas text card microphone button (default: {DictationDefaults.DefaultBaseUrl}).");

        _dictationAutoStart = Option("Automatically start local transcription server if unreachable", preferences.DictationAutoStart);
        Hint("When dictation is triggered and the server is unreachable, Canvas executes the launch command below and waits for it to become ready.");

        body.Children.Add(new TextBlock
        {
            Text = "Launch command",
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(0, 4, 0, 4)
        });
        _dictationLaunchCommand = new TextBox
        {
            Text = preferences.DictationLaunchCommand,
            Background = ZoneTheme.Brush("#131B27"),
            Foreground = ZoneTheme.Brush("#E2E8F0"),
            BorderBrush = ZoneTheme.Brush("#2D3B4E"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 6)
        };
        AutomationProperties.SetName(_dictationLaunchCommand, "Launch command");
        body.Children.Add(_dictationLaunchCommand);
        Hint("Command or executable line to run (e.g. python server.py or full path to server script).");

        body.Children.Add(new TextBlock
        {
            Text = "Working directory (optional)",
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(0, 4, 0, 4)
        });
        _dictationWorkingDirectory = new TextBox
        {
            Text = preferences.DictationWorkingDirectory,
            Background = ZoneTheme.Brush("#131B27"),
            Foreground = ZoneTheme.Brush("#E2E8F0"),
            BorderBrush = ZoneTheme.Brush("#2D3B4E"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 6)
        };
        AutomationProperties.SetName(_dictationWorkingDirectory, "Working directory");
        body.Children.Add(_dictationWorkingDirectory);
        Hint("Directory to run the launch command in. Leave blank to run without changing directory.");

        body.Children.Add(new TextBlock
        {
            Text = "Startup timeout (seconds)",
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Margin = new Thickness(0, 4, 0, 4)
        });
        _dictationBootTimeout = new TextBox
        {
            Text = preferences.DictationBootTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Background = ZoneTheme.Brush("#131B27"),
            Foreground = ZoneTheme.Brush("#E2E8F0"),
            BorderBrush = ZoneTheme.Brush("#2D3B4E"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 6)
        };
        AutomationProperties.SetName(_dictationBootTimeout, "Startup timeout (seconds)");
        body.Children.Add(_dictationBootTimeout);
        Hint($"Maximum time in seconds to wait for the transcription server to boot and report ready ({DictationBootOptions.MinimumTimeoutSeconds}..{DictationBootOptions.MaximumTimeoutSeconds}, default: {DictationBootOptions.DefaultTimeoutSeconds}).");
        if (!zoomOnly)
        {
            Heading("Guidian");
            body.Children.Add(new TextBlock
            {
                Text = "Guidian issuer",
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Margin = new Thickness(0, 0, 0, 4)
            });
            _guidianIssuer = new TextBox
            {
                Text = config.GuidianIssuerBase,
                Background = ZoneTheme.Brush("#131B27"),
                Foreground = ZoneTheme.Brush("#E2E8F0"),
                BorderBrush = ZoneTheme.Brush("#2D3B4E"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6),
                Margin = new Thickness(0, 0, 0, 6)
            };
            AutomationProperties.SetName(_guidianIssuer, "Guidian issuer");
            body.Children.Add(_guidianIssuer);
            Hint("Development issuer by default. Point this at the production Guidian address before release; only an https origin without a port or path is accepted.");
            _guidianWidget = Option("Show the focused task card in the top-left corner", config.GuidianShowFocusedTask);
            Hint("Read-only. Shows the roadmap milestone Guidian marks as the AI focus and its next open subtask, or Keine fokussierte Aufgabe when none is marked.");
            _guidianPanel = new GuidianConnectionPanel(() => GuidianServices.Get(config));
            body.Children.Add(_guidianPanel);
        }
        if (zoomOnly) body.Children.Clear();
        else Heading("Zoom");
        _zoomSettings = new ZoomSettingsControl(preferences);
        body.Children.Add(_zoomSettings);
        var save = ZoneTheme.Button("Save settings", () =>
        {
            try
            {
                var draft = config.Preferences;
                if (!zoomOnly)
                {
                    draft = draft with { Search = _search.IsChecked == true, AltPan = _altPan.IsChecked == true,
                        ZoomHotkey = _zoom.IsChecked == true, MouseCurve = _curve.IsChecked == true,
                        ScreenFixedWindows = _fixed.IsChecked == true, ClipOffscreen = _clip.IsChecked == true,
                        AutomaticMinimization = _parking.IsChecked == true, FlipRendering = _flip.IsChecked == true,
                        StartupIntro = _intro.IsChecked == true, ReducedIntroMotion = _reducedMotion.IsChecked == true,
                        LowQualityMode = _lowQuality.IsChecked == true, ShowTaskbarInCanvas = _taskbar.IsChecked == true,
                        SimplifyWindowCardsDuringMotion = _simplifyMovingCards.IsChecked == true,
                        AnimateWindowNavigation = _navigation.IsChecked == true,
                        AsyncDesktopHandoff = _asyncDesktopHandoff.IsChecked == true,
                        DesktopPanMomentum = _desktopMomentum.IsChecked == true, CanvasPanMomentum = _canvasMomentum.IsChecked == true };
                    if (_flightSettings != null)
                    {
                        if (!_flightSettings.TryApply(draft, out var flightDraft, out var flightError))
                        {
                            _status.Text = flightError;
                            return;
                        }
                        draft = flightDraft;
                    }
                    if (!DictationDefaults.TryNormalizeBaseUrl(_dictationServerUrl.Text, out var normalizedDictationUrl))
                    {
                        _status.Text = $"Transcription server URL must be a valid http:// or https:// address (default: {DictationDefaults.DefaultBaseUrl}).";
                        return;
                    }
                    int bootTimeout = DictationBootOptions.DefaultTimeoutSeconds;
                    if (!string.IsNullOrWhiteSpace(_dictationBootTimeout.Text))
                    {
                        if (!int.TryParse(_dictationBootTimeout.Text.Trim(), System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture, out bootTimeout)
                            || bootTimeout < DictationBootOptions.MinimumTimeoutSeconds
                            || bootTimeout > DictationBootOptions.MaximumTimeoutSeconds)
                        {
                            _status.Text = $"Startup timeout must be between {DictationBootOptions.MinimumTimeoutSeconds} and {DictationBootOptions.MaximumTimeoutSeconds} seconds.";
                            return;
                        }
                    }
                    draft = draft with
                    {
                        DictationServerUrl = normalizedDictationUrl,
                        DictationAutoStart = _dictationAutoStart.IsChecked == true,
                        DictationLaunchCommand = _dictationLaunchCommand.Text.Trim(),
                        DictationWorkingDirectory = _dictationWorkingDirectory.Text.Trim(),
                        DictationBootTimeoutSeconds = bootTimeout
                    };
                }
                if (!_zoomSettings.TryApply(draft, out var updated, out var error)) { _status.Text = error; return; }
                if (!zoomOnly)
                {
                    // Never fall back to the development issuer silently: a typo must not move the
                    // account connection, and its tokens, to a host the user did not choose.
                    if (!GuidianOptions.TryNormalize(_guidianIssuer?.Text, out string guidianIssuer))
                    {
                        _status.Text = "The Guidian issuer must be an https origin without a port or path, for example https://guidian.example.com.";
                        return;
                    }
                    config.SetGuidianIssuerBase(guidianIssuer);
                    config.SetGuidianShowFocusedTask(_guidianWidget?.IsChecked == true);
                }
                config.SavePreferences(updated);
                applied(); Close();
            }
            catch (Exception ex) { _status.Text = "Settings could not be saved. " + ex.Message; }
        });
        save.IsDefault = true;
        var cancel = ZoneTheme.Button("Cancel", Close); cancel.IsCancel = true;
        save.Margin = new Thickness(0, 0, 6, 0); cancel.Margin = new Thickness(6, 0, 0, 0);
        actions.Children.Add(save); actions.Children.Add(cancel); footer.Children.Add(actions);
        Closed += (_, _) => _guidianPanel?.Dispose();
    }
}

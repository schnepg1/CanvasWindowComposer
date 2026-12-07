using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using CanvasDesktop;
using Canvas = CanvasDesktop.Core.Canvas;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace CanvasDesktop.Tests;

[CollectionDefinition("ShellViews", DisableParallelization = true)]
public class ShellViewCollection;

[Collection("ShellViews")]
public class SettingsWindowTests
{
    [Theory]
    [InlineData(true, "Save settings")]
    [InlineData(false, "Save settings")]
    [InlineData(false, "Cancel")]
    public void CanvasPeekSettingsKeepDelayWhenDisabledAndOnlySaveOnRequest(bool enabled, string action)
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-peek-settings-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                var original = config.Preferences;
                var window = new SettingsWindow(config, () => { }, zoomOnly: true);
                var delay = WorkspaceViewTests.Descendants(window).OfType<Slider>()
                    .Single(s => System.Windows.Automation.AutomationProperties.GetName(s) == "Preview hover delay (milliseconds)");
                var toggle = WorkspaceViewTests.Descendants(window).OfType<CheckBox>()
                    .Single(b => Equals(b.Content, "Hover to preview windows (Canvas Peek)"));
                delay.Value = 1800;
                toggle.IsChecked = false; Assert.False(delay.IsEnabled); Assert.Equal(1800, delay.Value);
                toggle.IsChecked = true; Assert.True(delay.IsEnabled); Assert.Equal(1800, delay.Value);
                toggle.IsChecked = enabled;
                Assert.Equal(original, config.Preferences);
                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, action))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var expected = action == "Save settings"
                    ? original with { EnableCanvasPeek = enabled, CanvasPeekDelayMs = 1800 } : original;
                using var reopened = new AppConfig(directory: directory); reopened.Load();
                Assert.Equal(expected, reopened.Preferences);
            }
            finally { Directory.Delete(directory, true); }
        });

    [Theory]
    [InlineData(true, "Save settings")]
    [InlineData(false, "Save settings")]
    [InlineData(false, "Cancel")]
    public void ShortcutZoomOutToggleKeepsItsAmountAndOnlySavesOnRequest(bool enabled, string action)
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-shortcut-zoom-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                var original = config.Preferences;
                var window = new SettingsWindow(config, () => { }, zoomOnly: true);
                var amount = WorkspaceViewTests.Descendants(window).OfType<Slider>().First();
                var toggle = WorkspaceViewTests.Descendants(window).OfType<CheckBox>()
                    .Single(b => Equals(b.Content, "Zoom out on Alt+Q"));
                amount.Value = 37;
                toggle.IsChecked = false; Assert.False(amount.IsEnabled); Assert.Equal(37, amount.Value);
                toggle.IsChecked = true; Assert.True(amount.IsEnabled); Assert.Equal(37, amount.Value);
                toggle.IsChecked = enabled;
                Assert.Equal(original, config.Preferences);
                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, action))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var expected = action == "Save settings"
                    ? original with { ShortcutZoomOut = enabled, ShortcutZoomOutAmount = .37 } : original;
                using var reopened = new AppConfig(directory: directory); reopened.Load();
                Assert.Equal(expected, reopened.Preferences);
                Assert.False(reopened.DisableZoomHotkey);
            }
            finally { Directory.Delete(directory, true); }
        });

    [Theory]
    [InlineData(true, "Save settings")]
    [InlineData(false, "Save settings")]
    [InlineData(true, "Cancel")]
    [InlineData(false, "Cancel")]
    [InlineData(true, "Escape")]
    [InlineData(false, "Escape")]
    [Trait("Category", "NativeRendering")]
    public void ClosingSettingsDuringDeactivationDoesNotReenterClose(bool zoomOnly, string action)
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-settings-close-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                var original = config.Preferences;
                var canvas = new Canvas(); var api = new FakeWindowApi(); var input = new FakeInputRouter();
                using var wm = new WindowManager(canvas, api, config, input, new FakeClock());
                using var overview = new OverviewManager(canvas, wm, api, input, config);
                overview.TransitionTo(OverviewMode.Zooming);
                overview.ShowSettings(zoomOnly);
                var popup = overview.SettingsPopup!;
                var zoomSettings = WorkspaceViewTests.Descendants(popup).OfType<ZoomSettingsControl>().Single();
                var sliders = WorkspaceViewTests.Descendants(zoomSettings).OfType<Slider>().Skip(2).Take(4).ToArray();
                sliders[0].Value = 35; sliders[1].Value = 43;
                sliders[2].Value = 8; sliders[3].Value = 12;
                int closings = 0;
                popup.Closing += (_, _) =>
                {
                    closings++;
                    // Force the native close/deactivate ordering even without desktop focus.
                    typeof(Window).GetMethod("OnDeactivated", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                        .Invoke(popup, [EventArgs.Empty]);
                };
                if (action == "Escape") overview.HandleEscape();
                else WorkspaceViewTests.Descendants(popup).OfType<Button>().Single(b => Equals(b.Content, action))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, closings);
                Assert.Null(overview.SettingsPopup);
                Assert.Equal(OverviewMode.Zooming, overview.CurrentMode);
                Assert.False(overview.CanvasInputSuspended);
                if (action == "Save settings")
                {
                    using var reopened = new AppConfig(directory: directory); reopened.Load();
                    Assert.Equal(.35, reopened.OverviewCardEnterZoom);
                    Assert.Equal(.43, reopened.OverviewCardExitZoom);
                    Assert.Equal(.08, reopened.OverviewSimpleCardEnterZoom);
                    Assert.Equal(.12, reopened.OverviewSimpleCardExitZoom);
                }
                else Assert.Equal(original, config.Preferences);
            }
            finally { Directory.Delete(directory, true); }
        });

    [Fact]
    public void ZoomPopupSavesPercentagesAndPreservesOtherSettingsChangedWhileOpen()
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-zoom-save-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                int applied = 0;
                var window = new SettingsWindow(config, () => applied++, zoomOnly: true);
                WorkspaceViewTests.Render(window, "zoom-settings-popup-preview.png");
                window.Width = 360; window.Height = 420;
                WorkspaceViewTests.Render(window, "zoom-settings-popup-small-150-preview.png", 1.5);
                var sliders = WorkspaceViewTests.Descendants(window).OfType<Slider>().Skip(2).Take(4).ToArray();
                Assert.Equal(4, sliders.Length);
                sliders[0].Value = 55; sliders[1].Value = 65;
                sliders[2].Value = 15; sliders[3].Value = 22;
                config.SavePreferences(config.Preferences with { LowQualityMode = true, Search = false,
                    DesktopPanMomentum = false, CanvasPanMomentum = false });
                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "Save settings"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, applied);
                using var reloaded = new AppConfig(directory: directory); reloaded.Load();
                Assert.Equal(0.55, reloaded.OverviewCardEnterZoom);
                Assert.Equal(0.65, reloaded.OverviewCardExitZoom);
                Assert.Equal(0.15, reloaded.OverviewSimpleCardEnterZoom);
                Assert.Equal(0.22, reloaded.OverviewSimpleCardExitZoom);
                Assert.True(reloaded.LowQualityMode);
                Assert.True(reloaded.DisableSearch);
                Assert.False(reloaded.DesktopPanMomentum);
                Assert.False(reloaded.CanvasPanMomentum);
                Assert.False(reloaded.EnableAutomaticMinimization);
            }
            finally { Directory.Delete(directory, true); }
        });

    [Fact]
    public void InvalidThresholdOrderDoesNotSaveAndResetRemainsDetachedUntilSave()
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-zoom-validation-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                var before = File.ReadAllText(Path.Combine(directory, "config.ini"));
                int applied = 0;
                var window = new SettingsWindow(config, () => applied++, zoomOnly: true);
                var sliders = WorkspaceViewTests.Descendants(window).OfType<Slider>().Skip(2).Take(4).ToArray();
                sliders[0].Value = 80;
                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "Save settings"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(0, applied);
                Assert.Contains(WorkspaceViewTests.Descendants(window).OfType<TextBlock>(), b => b.Text.Contains("must be higher"));
                var delay = WorkspaceViewTests.Descendants(window).OfType<Slider>()
                    .Single(s => System.Windows.Automation.AutomationProperties.GetName(s) == "Preview hover delay (milliseconds)");
                delay.Value = 2300;
                WorkspaceViewTests.Descendants(window).OfType<CheckBox>()
                    .Single(b => Equals(b.Content, "Hover to preview windows (Canvas Peek)")).IsChecked = false;
                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "Reset zoom defaults"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(new double[] { 40, 45, 10, 13 }, sliders.Select(s => s.Value));
                Assert.Equal(15, WorkspaceViewTests.Descendants(window).OfType<Slider>().First().Value);
                Assert.Equal(1000, delay.Value);
                Assert.True(WorkspaceViewTests.Descendants(window).OfType<CheckBox>()
                    .Single(b => Equals(b.Content, "Hover to preview windows (Canvas Peek)")).IsChecked);
                window.Close();
                Assert.Equal(before, File.ReadAllText(Path.Combine(directory, "config.ini")));
            }
            finally { Directory.Delete(directory, true); }
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void SettingsPopupStaysAboveCanvasPanelsAndEscapeAndHideCloseOnlyThePopup()
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-settings-owner-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                var canvas = new Canvas(); var api = new FakeWindowApi(); var input = new FakeInputRouter();
                using var wm = new WindowManager(canvas, api, config, input, new FakeClock());
                using var overview = new OverviewManager(canvas, wm, api, input, config);
                var desktops = new FakeVirtualDesktops();
                using var stateCache = new DesktopStateCache(canvas, wm, overview, desktops);
                overview.AttachAnnotations(desktops, Path.Combine(directory, "annotations.json"), stateCache);
                using var minimap = new MinimapOverlay(canvas, input, stateCache, overview: overview);
                overview.TransitionTo(OverviewMode.Zooming);
                var pass = Assert.IsType<OverviewOverlay>(System.Windows.Forms.Control.FromHandle(overview.MonitorHandles[0]));
                var controls = pass.ZoomControls!;
                Assert.True(controls.Visible);
                var zoomButton = controls.Controls.OfType<System.Windows.Forms.Button>().Single(b => b.AccessibleName == "Zoom settings");
                var settingsButton = controls.Controls.OfType<System.Windows.Forms.Button>().Single(b => b.AccessibleName == "Canvas settings");
                Assert.True(settingsButton.Left < zoomButton.Left);
                zoomButton.PerformClick();
                var popup = overview.SettingsPopup!;
                Assert.True(popup.IsVisible); Assert.True(popup.Topmost);
                var popupInterop = new WindowInteropHelper(popup);
                Assert.Contains(popupInterop.Owner, overview.MonitorHandles);
                Assert.True(overview.LayerCoordinator.IsRegistered("Settings"));

                // Force the minimap's independent raise while it is visible,
                // then refresh all layers, including its subscriber.
                typeof(MinimapOverlay).GetMethod("RaiseWithoutActivation",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                    .Invoke(minimap, null);
                Assert.True(CanvasZOrder.IsWindowAbove(popupInterop.Handle, minimap.Handle),
                    "Settings must stay above an independently raised minimap.");
                overview.RefreshConfig();
                var dock = Assert.IsType<UnifiedDockWindow>(overview.UnifiedDock);
                Assert.True(CanvasZOrder.IsWindowAbove(popupInterop.Handle, new WindowInteropHelper(dock).Handle));
                Assert.True(CanvasZOrder.IsWindowAbove(popupInterop.Handle, minimap.Handle));
                Assert.True(overview.CanvasInputSuspended);
                overview.HandleEscape();
                Assert.Null(overview.SettingsPopup);
                Assert.False(overview.LayerCoordinator.IsRegistered("Settings"));
                Assert.Equal(0, CanvasZOrder.ActivePriorityPopupCount);
                Assert.Equal(OverviewMode.Zooming, overview.CurrentMode);
                Assert.False(overview.CanvasInputSuspended);
                settingsButton.PerformClick();
                Assert.False(overview.SettingsPopup!.ZoomOnly);
                overview.TransitionTo(OverviewMode.Hidden);
                Assert.Null(overview.SettingsPopup);
            }
            finally { Directory.Delete(directory, true); }
        });

    [Fact]
    [Trait("Category", "NativeRendering")]
    public void ReopeningDesktopSettingsInCanvasKeepsPendingEdits()
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-settings-reopen-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory);
                config.Load();
                var original = config.Preferences;
                var canvas = new Canvas();
                var api = new FakeWindowApi();
                var input = new FakeInputRouter();
                using var wm = new WindowManager(canvas, api, config, input, new FakeClock());
                using var overview = new OverviewManager(canvas, wm, api, input, config);

                // The system tray opens this same standalone Settings entry point.
                overview.ShowSettings();
                var window = Assert.IsType<SettingsWindow>(overview.SettingsPopup);
                Assert.True(window.ShowInTaskbar);
                Assert.False(window.Topmost);
                var editor = WorkspaceViewTests.Descendants(window).OfType<ZoomSettingsControl>().Single();
                var amount = WorkspaceViewTests.Descendants(editor).OfType<Slider>().First();
                amount.Value = 37;
                window.WindowState = System.Windows.WindowState.Minimized;
                overview.ShowSettings();
                Assert.Same(window, overview.SettingsPopup);
                Assert.Equal(System.Windows.WindowState.Normal, window.WindowState);

                overview.TransitionTo(OverviewMode.Zooming);
                overview.ShowSettings();
                Assert.Same(window, overview.SettingsPopup);
                Assert.Equal(37, amount.Value);
                Assert.False(window.ShowInTaskbar);
                Assert.True(window.Topmost);
                var interop = new WindowInteropHelper(window);
                Assert.Contains(interop.Owner, overview.MonitorHandles);
                var nativeOwner = PInvoke.GetWindow((HWND)interop.Handle, GET_WINDOW_CMD.GW_OWNER);
                Assert.Equal((HWND)interop.Owner, nativeOwner);
                Assert.True(CanvasZOrder.IsWindowAbove(interop.Handle, interop.Owner),
                    "Settings must be above the canvas after switching to its owned presentation.");

                overview.HandleEscape();
                Assert.Null(overview.SettingsPopup);
                Assert.Equal(original, config.Preferences);
            }
            finally { Directory.Delete(directory, true); }
        });

    [Theory]
    [InlineData("Save settings", false, true)]
    [InlineData("Save settings", true, false)]
    [InlineData("Cancel", false, false)]
    public void PanMomentumCheckboxesAreIndependentAndCancelKeepsRunningPreferences(string action, bool desktop, bool canvas)
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-momentum-settings-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                int applied = 0;
                var original = config.Preferences;
                var window = new SettingsWindow(config, () => applied++);
                var boxes = WorkspaceViewTests.Descendants(window).OfType<CheckBox>().ToArray();
                boxes.Single(b => (b.Content as TextBlock)?.Text == "Desktop pan momentum").IsChecked = desktop;
                boxes.Single(b => (b.Content as TextBlock)?.Text == "Canvas pan momentum").IsChecked = canvas;
                Assert.Equal(original, config.Preferences);
                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, action))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var expected = action == "Save settings"
                    ? original with { DesktopPanMomentum = desktop, CanvasPanMomentum = canvas } : original;
                Assert.Equal(action == "Save settings" ? 1 : 0, applied);
                Assert.Equal(expected, config.Preferences);
                using var reopened = new AppConfig(directory: directory); reopened.Load();
                Assert.Equal(expected, reopened.Preferences);
                window.Close();
            }
            finally { Directory.Delete(directory, true); }
        });

    [Theory]
    [InlineData("Save settings", false)]
    [InlineData("Cancel", false)]
    public void ZoomAccelerationCheckboxTogglesAndSavesOnlyOnRequest(string action, bool zoomAcceleration)
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-zoom-accel-settings-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                int applied = 0;
                var original = config.Preferences;
                var window = new SettingsWindow(config, () => applied++, zoomOnly: true);
                var toggle = WorkspaceViewTests.Descendants(window).OfType<CheckBox>()
                    .Single(b => Equals(b.Content, "Zoom acceleration"));
                toggle.IsChecked = zoomAcceleration;
                Assert.Equal(original, config.Preferences);
                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, action))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var expected = action == "Save settings"
                    ? original with { ZoomAcceleration = zoomAcceleration } : original;
                Assert.Equal(action == "Save settings" ? 1 : 0, applied);
                Assert.Equal(expected, config.Preferences);
                using var reopened = new AppConfig(directory: directory); reopened.Load();
                Assert.Equal(expected, reopened.Preferences);
                window.Close();
            }
            finally { Directory.Delete(directory, true); }
        });

    [Fact]
    public void ZoomAcceleration_DisabledWhenSmoothZoomIsUnchecked()
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-zoom-accel-coupling-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                var window = new SettingsWindow(config, () => { }, zoomOnly: true);
                var smoothToggle = WorkspaceViewTests.Descendants(window).OfType<CheckBox>()
                    .Single(b => Equals(b.Content, "Smooth canvas zooming"));
                var accelToggle = WorkspaceViewTests.Descendants(window).OfType<CheckBox>()
                    .Single(b => Equals(b.Content, "Zoom acceleration"));

                Assert.True(accelToggle.IsEnabled);
                smoothToggle.IsChecked = false;
                Assert.False(accelToggle.IsEnabled);
                smoothToggle.IsChecked = true;
                Assert.True(accelToggle.IsEnabled);
                window.Close();
            }
            finally { Directory.Delete(directory, true); }
        });

    [Fact]
    public void ZoomAcceleration_ResetDefaultsRestoresCheckedState()
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-zoom-accel-reset-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                config.SavePreferences(config.Preferences with { ZoomAcceleration = false });
                var window = new SettingsWindow(config, () => { }, zoomOnly: true);
                var accelToggle = WorkspaceViewTests.Descendants(window).OfType<CheckBox>()
                    .Single(b => Equals(b.Content, "Zoom acceleration"));
                Assert.False(accelToggle.IsChecked);

                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "Reset zoom defaults"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(accelToggle.IsChecked);
                window.Close();
            }
            finally { Directory.Delete(directory, true); }
        });

    [Theory]
    [InlineData("Save settings", false)]
    [InlineData("Cancel", false)]
    public void SmoothZoomCheckboxTogglesAndSavesOnlyOnRequest(string action, bool smoothZoom)
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-smooth-zoom-settings-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                int applied = 0;
                var original = config.Preferences;
                var window = new SettingsWindow(config, () => applied++, zoomOnly: true);
                var toggle = WorkspaceViewTests.Descendants(window).OfType<CheckBox>()
                    .Single(b => Equals(b.Content, "Smooth canvas zooming"));
                toggle.IsChecked = smoothZoom;
                Assert.Equal(original, config.Preferences);
                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, action))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var expected = action == "Save settings"
                    ? original with { SmoothZoom = smoothZoom } : original;
                Assert.Equal(action == "Save settings" ? 1 : 0, applied);
                Assert.Equal(expected, config.Preferences);
                using var reopened = new AppConfig(directory: directory); reopened.Load();
                Assert.Equal(expected, reopened.Preferences);
                window.Close();
            }
            finally { Directory.Delete(directory, true); }
        });

    [Theory]
    [InlineData("Save settings", 250)]
    [InlineData("Cancel", 300)]
    public void MaximumZoomSliderSavesOnlyOnRequest(string action, double value)
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-max-zoom-settings-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                int applied = 0;
                var original = config.Preferences;
                var window = new SettingsWindow(config, () => applied++, zoomOnly: true);
                var slider = WorkspaceViewTests.Descendants(window).OfType<Slider>()
                    .Single(s => System.Windows.Automation.AutomationProperties.GetName(s) == "Maximum zoom (magnifier) (percent)");
                slider.Value = value;
                Assert.Equal(original, config.Preferences);
                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, action))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var expected = action == "Save settings"
                    ? original with { MaximumZoom = value / 100 } : original;
                Assert.Equal(action == "Save settings" ? 1 : 0, applied);
                Assert.Equal(expected, config.Preferences);
                using var reopened = new AppConfig(directory: directory); reopened.Load();
                Assert.Equal(expected, reopened.Preferences);
                window.Close();
            }
            finally { Directory.Delete(directory, true); }
        });

    [Fact]
    public void OpeningEditingAndClosingSettingsDoesNotEnableExperimentalOptions()
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-settings-view-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                var before = File.ReadAllText(Path.Combine(directory, "config.ini"));
                var window = new SettingsWindow(config, () => throw new Exception("Cancel must not apply"));
                foreach (var box in WorkspaceViewTests.Descendants(window).OfType<CheckBox>()) box.IsChecked = true;
                window.Close();
                Assert.False(config.EnableAutomaticMinimization); Assert.False(config.EnableFlipRendering);
                Assert.False(config.LowQualityMode);
                Assert.False(config.SimplifyWindowCardsDuringMotion);
                Assert.Equal(before, File.ReadAllText(Path.Combine(directory, "config.ini")));
            }
            finally { Directory.Delete(directory, true); }
        });

    [Fact]
    public void SavingSettingsUsesTheExistingConfigAndRendersAtDifferentSizes()
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-settings-save-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                int applied = 0;
                var window = new SettingsWindow(config, () => applied++);
                WorkspaceViewTests.Render(window, "settings-shell-preview.png");
                window.Width = 440; window.Height = 420;
                WorkspaceViewTests.Render(window, "settings-shell-small-150-preview.png", 1.5);
                // Retain these owned-window renders with the CI results for visual review.
                string renders = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../..", "TestResults", "PanMomentum"));
                Directory.CreateDirectory(renders);
                foreach (var name in new[] { "settings-shell-preview.png", "settings-shell-small-150-preview.png" })
                    File.Copy(Path.Combine(AppContext.BaseDirectory, name), Path.Combine(renders, name), true);
                var boxes = WorkspaceViewTests.Descendants(window).OfType<CheckBox>().ToArray();
                // 26 options plus the Guidian focused task card toggle.
                Assert.Equal(27, boxes.Length);
                boxes[0].IsChecked = false;
                boxes.Single(b => (b.Content as TextBlock)?.Text == "Animate navigation to apps selected with Alt+Tab or the taskbar").IsChecked = false;
                boxes.Single(b => (b.Content as TextBlock)?.Text == "Show Windows taskbar in canvas view").IsChecked = false;
                boxes.Single(b => (b.Content as TextBlock)?.Text == "Low quality mode").IsChecked = true;
                boxes.Single(b => (b.Content as TextBlock)?.Text == "Show plain rectangles for distant windows during motion").IsChecked = true;
                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "Save settings"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, applied); Assert.True(config.DisableSearch);
                Assert.True(config.LowQualityMode);
                Assert.True(config.SimplifyWindowCardsDuringMotion);
                Assert.False(config.ShowTaskbarInCanvas);
                Assert.False(config.AnimateWindowNavigation);
                Assert.False(config.EnableAutomaticMinimization); Assert.False(config.EnableFlipRendering);
                window.Close();
            }
            finally { Directory.Delete(directory, true); }
        });

    [Fact]
    public void DictationServerUrlValidatesAndSavesOnlyWhenValid()
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-dictation-settings-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                int applied = 0;
                var window = new SettingsWindow(config, () => applied++);
                var urlBox = WorkspaceViewTests.Descendants(window).OfType<TextBox>()
                    .Single(tb => System.Windows.Automation.AutomationProperties.GetName(tb) == "Local transcription server URL");
                Assert.Equal(CanvasDesktop.Dictation.DictationDefaults.DefaultBaseUrl, urlBox.Text);

                urlBox.Text = "ftp://invalid-scheme";
                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "Save settings"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(0, applied);
                Assert.Equal(CanvasDesktop.Dictation.DictationDefaults.DefaultBaseUrl, config.DictationServerUrl);

                urlBox.Text = "http://127.0.0.1:9001/";
                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "Save settings"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, applied);
                Assert.Equal("http://127.0.0.1:9001", config.DictationServerUrl);

                using var reopened = new AppConfig(directory: directory); reopened.Load();
                Assert.Equal("http://127.0.0.1:9001", reopened.DictationServerUrl);
                window.Close();
            }
            finally { Directory.Delete(directory, true); }
        });

    [Fact]
    public void DictationAutoBootSettingsValidateAndSave()
        => WorkspaceViewTests.OnSta(() =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "canvas-dictation-autoboot-settings-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var config = new AppConfig(directory: directory); config.Load();
                int applied = 0;
                var window = new SettingsWindow(config, () => applied++);

                var autoStartBox = WorkspaceViewTests.Descendants(window).OfType<CheckBox>()
                    .Single(b => (b.Content as TextBlock)?.Text == "Automatically start local transcription server if unreachable");
                var launchCmdBox = WorkspaceViewTests.Descendants(window).OfType<TextBox>()
                    .Single(tb => System.Windows.Automation.AutomationProperties.GetName(tb) == "Launch command");
                var workDirBox = WorkspaceViewTests.Descendants(window).OfType<TextBox>()
                    .Single(tb => System.Windows.Automation.AutomationProperties.GetName(tb) == "Working directory");
                var timeoutBox = WorkspaceViewTests.Descendants(window).OfType<TextBox>()
                    .Single(tb => System.Windows.Automation.AutomationProperties.GetName(tb) == "Startup timeout (seconds)");

                Assert.True(autoStartBox.IsChecked);
                Assert.Equal(string.Empty, launchCmdBox.Text);
                Assert.Equal(string.Empty, workDirBox.Text);
                Assert.Equal("60", timeoutBox.Text);

                // Invalid timeout (< 5) fails validation
                autoStartBox.IsChecked = false;
                launchCmdBox.Text = "python server.py";
                timeoutBox.Text = "2";

                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "Save settings"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(0, applied);
                Assert.True(config.DictationAutoStart);

                // Valid settings save cleanly
                timeoutBox.Text = "45";
                workDirBox.Text = "C:\\Tools";

                WorkspaceViewTests.Descendants(window).OfType<Button>().Single(b => Equals(b.Content, "Save settings"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, applied);
                Assert.False(config.DictationAutoStart);
                Assert.Equal("python server.py", config.DictationLaunchCommand);
                Assert.Equal("C:\\Tools", config.DictationWorkingDirectory);
                Assert.Equal(45, config.DictationBootTimeoutSeconds);

                using var reopened = new AppConfig(directory: directory); reopened.Load();
                Assert.False(reopened.DictationAutoStart);
                Assert.Equal("python server.py", reopened.DictationLaunchCommand);
                Assert.Equal("C:\\Tools", reopened.DictationWorkingDirectory);
                Assert.Equal(45, reopened.DictationBootTimeoutSeconds);
                window.Close();
            }
            finally { Directory.Delete(directory, true); }
        });
}

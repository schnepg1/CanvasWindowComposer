using System;
using System.Linq;
using System.Windows;
using System.Windows.Interop;

namespace CanvasDesktop.Overlays;

internal sealed partial class OverviewManager
{
    private const string SettingsLayer = "Settings";
    private SettingsWindow? _settingsWindow;
    private bool _settingsOverCanvas;
    internal SettingsWindow? SettingsPopup => _settingsWindow;
    public event Action? SettingsApplied;

    public void ShowSettings(bool zoomOnly = false, OverviewOverlay? pass = null)
    {
        if (_disposed || _appConfig is not AppConfig config) return;
        if (CurrentMode == OverviewMode.Zooming)
            pass ??= _passes.FirstOrDefault(p => p.Visible && p.Screen.Primary) ?? _passes.FirstOrDefault(p => p.Visible);

        if (_settingsWindow is { } existing)
        {
            if (existing.ZoomOnly == zoomOnly)
            {
                if (pass != null && !_settingsOverCanvas)
                    PresentSettingsOverCanvas(existing, pass);
                else if (existing.WindowState == System.Windows.WindowState.Minimized)
                    existing.WindowState = System.Windows.WindowState.Normal;
                ActivateSettings(existing);
                return;
            }
            CloseSettingsPopup();
        }
        CancelInertia();
        CancelInteraction();
        CloseActiveMenus();
        var window = new SettingsWindow(config, () => { RefreshConfig(); SettingsApplied?.Invoke(); }, zoomOnly);
        _settingsWindow = window;
        window.Closed += (_, _) =>
        {
            if (_settingsWindow != window) return;
            _layerCoordinator.Unregister(SettingsLayer);
            _settingsWindow = null;
            bool focus = _settingsOverCanvas;
            _settingsOverCanvas = false;
            if (focus) FocusOverview();
        };
        System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(window);
        if (pass != null) PresentSettingsOverCanvas(window, pass);
        else window.Show();
        ActivateSettings(window);
    }

    private void ActivateSettings(SettingsWindow window)
    {
        window.Activate();
        // Activation can leave a newly attached owner ahead of Settings.
        if (_settingsOverCanvas) RaiseCanvasPanels();
    }

    private void PresentSettingsOverCanvas(SettingsWindow window, OverviewOverlay pass)
    {
        _settingsOverCanvas = true;
        window.WindowState = System.Windows.WindowState.Normal;
        window.WindowStyle = WindowStyle.None;
        window.ResizeMode = ResizeMode.NoResize;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.BorderBrush = ZoneTheme.Brush("#475569");
        window.BorderThickness = new Thickness(1);
        var interop = new WindowInteropHelper(window) { Owner = pass.Handle };
        window.ShowInTaskbar = false;
        CanvasZOrder.AttachWpfClampHook(window, () => ShouldClampCanvasPanelsBelowTaskbar);
        window.Topmost = true;
        IntPtr hwnd = interop.EnsureHandle();
        CanvasZOrder.RegisterPriorityWindow(window);
        // The minimap can raise itself independently. The priority ceiling keeps
        // those raises below Settings as well as the coordinator's panel raises.
        const SET_WINDOW_POS_FLAGS preserveOwner =
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_NOOWNERZORDER;
        _layerCoordinator.Register(CanvasLayerTier.ContextPopups, SettingsLayer,
            () => CanvasZOrder.PlaceAtCeiling(hwnd, ShouldClampCanvasPanelsBelowTaskbar,
                preserveOwner | SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE),
            () => window.IsVisible);

        // Place in physical pixels after creating the HWND so mixed-DPI monitors work.
        var area = pass.Screen.WorkingArea;
        double scale = pass.DeviceDpi / 96.0;
        window.MinWidth = Math.Min(window.MinWidth, area.Width / scale);
        window.MinHeight = Math.Min(window.MinHeight, area.Height / scale);
        window.Width = Math.Min(window.Width, (area.Width - 24) / scale);
        window.Height = Math.Min(window.Height, (area.Height - 80) / scale);
        if (!window.IsVisible) window.Show();
        else window.UpdateLayout();
        int width = (int)Math.Ceiling(window.ActualWidth * scale);
        int height = (int)Math.Ceiling(window.ActualHeight * scale);
        int x = Math.Clamp(pass.OriginX + (int)(20 * scale), area.Left, Math.Max(area.Left, area.Right - width));
        int y = Math.Clamp(pass.OriginY + (int)(62 * scale), area.Top, Math.Max(area.Top, area.Bottom - height));
        CanvasZOrder.PlaceAtCeiling(hwnd, ShouldClampCanvasPanelsBelowTaskbar, preserveOwner, x, y, width, height);

        void DismissOnDeactivate(object? sender, EventArgs args)
        {
            // Let a click-away keep focus on its destination.
            _settingsOverCanvas = false;
            window.Close();
        }
        window.Deactivated += DismissOnDeactivate;
        // Save, Cancel and Escape can deactivate the window during Close.
        window.Closing += (_, _) => window.Deactivated -= DismissOnDeactivate;
    }

    private bool CloseSettingsPopup(bool canvasOnly = false)
    {
        if (_settingsWindow == null || (canvasOnly && !_settingsOverCanvas)) return false;
        _settingsWindow.Close();
        return true;
    }
}

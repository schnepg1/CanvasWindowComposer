using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace CanvasDesktop.Hosting;

internal sealed class TrayApp : ApplicationContext
{
    private const int ReconcileTimerIntervalMs = 500;
    private const int TrayIconSizePx = 32;
    private const float IconLineWidth = 2f;
    private const int IconArrowLength = 10;
    private const int IconArrowHead = 3;

    private readonly IClock _clock;
    private readonly IScreens _screens;
    private readonly AppConfig _config;
    private readonly NotifyIcon _trayIcon;
    private readonly Timer _bgTimer;
    private readonly Canvas _canvas;
    private readonly WindowManager _wm;
    private readonly VirtualDesktopService _vds;
    private readonly SearchOverlay _search;
    private readonly OverviewManager _overview;
    private readonly Win32InputRouter _input;
    private readonly DesktopStateCache _desktops;
    private readonly ForegroundCoordinator _foreground;
    private readonly WorkspaceService _workspace;
    private readonly ZoneUi _zoneUi;
    private readonly BackgroundCoordinator _backgrounds;
    private WorkspaceWindow? _workspaceWindow;
    private readonly ApplicationLifecycle _lifecycle = new(failure => Log($"Shutdown step '{failure.Step}' failed: {failure.Error}"));
    private readonly Control _dispatcher;
    private bool _enabled = true;
    private bool _autosaveWarningShown;
    private bool _exitRequested;
    private bool _deferredExitPending;
    private long _deferredExitAt;
    private DesktopSessionGuard? _sessionGuard;
    private AppUpdateController? _updates;
    private UpdateWindow? _updateWindow;
    private Action? _pendingUpdate;
    private Action? _updateRestartAfterHandoff;
    private bool _refreshAfterHandoff;

    private bool HandoffBlocksTrayPlacement
        => _overview.DesktopHandoffPending || _wm.HasDesktopPlacementReservation || _desktops.HasPendingSwitch;
    private string? _notifiedUpdate;

    public TrayApp(IClock? clock = null, IScreens? screens = null)
    {
        // Platform services (input hooks, diagnostics) log through this seam instead
        // of reaching up into the app shell.
        PlatformLog.Install(new PlatformLogSink());
        try
        {
            _dispatcher = _lifecycle.Own(new Control(), ShutdownPhase.ReleaseUi, "UI dispatcher");
            _clock = clock ?? SystemClock.Instance;
            _screens = screens ?? WinFormsScreens.Instance;
            _config = _lifecycle.Own(new AppConfig(_clock), ShutdownPhase.Quiesce, "Configuration watcher");
            _config.Load();
            _config.StartObservingChanges();
            GridRenderer.CompileShaders();

            var winApi = new Win32WindowApi(_screens);
            _vds = _lifecycle.Own(new VirtualDesktopService(), ShutdownPhase.StopServices, "Virtual desktop poller");
            _canvas = new Canvas();
            _input = _lifecycle.Own(new Win32InputRouter(_config, PlatformLog.Default), ShutdownPhase.StopServices, "Input hooks");
            _lifecycle.Register(ShutdownPhase.Quiesce, "Disable input", () => _input.Enabled = false);
            _wm = new WindowManager(_canvas, winApi, _config, _input, _clock, _vds, useAsyncProjection: true);
            _lifecycle.Register(ShutdownPhase.RecoverWindows, "Restore desktop windows", _wm.RestoreDesktopViewport);
            _lifecycle.Register(ShutdownPhase.ReleaseUi, "Window manager fallback disposal", _wm.Dispose);
            _overview = new OverviewManager(_canvas, _wm, winApi, _input, _config, _screens,
                requestDesktopPlacement: RequestDesktopPlacement, log: PlatformLog.Default);
            _lifecycle.Register(ShutdownPhase.FinalizeLayout, "Close overview", () => _overview.TransitionTo(OverviewMode.Hidden));
            _lifecycle.Register(ShutdownPhase.FinalizeLayout, "Overview resources", _overview.Dispose);
            _overview.Warmup();
            _foreground = _lifecycle.Own(new ForegroundCoordinator(_canvas, _overview, _input, _clock, _screens),
                ShutdownPhase.Quiesce, "Foreground subscriptions");
            _desktops = _lifecycle.Own(new DesktopStateCache(_canvas, _wm, _overview, _vds),
                ShutdownPhase.StopServices, "Desktop cache subscriptions");
            _overview.DesktopHandoffRecovered += _desktops.ApplyPendingSwitch;
            _workspace = WorkspaceComposition.Create(_canvas, _wm, winApi, _vds, _desktops, screens: _screens, clock: _clock);
            _workspace.SaveStateChanged += OnWorkspaceSaveStateChanged;
            _lifecycle.Register(ShutdownPhase.SaveWorkspace, "Save workspace and remove placeholders",
                () => _workspace.Stop(save: _lifecycle.StartupCompleted));
            _workspace.LaunchFailed += message => MessageBox.Show(message, "Saved workspace",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            _lifecycle.Register(ShutdownPhase.ReleaseUi, "Workspace and settings windows", () =>
            {
                _workspaceWindow?.Close();
            });
            _zoneUi = _lifecycle.Own(new ZoneUi(_workspace, _overview), ShutdownPhase.ReleaseUi, "Project area UI");

            _overview.AttachAnnotations(_vds, stateCache: _desktops);
            _overview.AttachTutorial();
            _overview.StartAgentCliServer();
            _backgrounds = _lifecycle.Own(new BackgroundCoordinator(_canvas, _overview, _vds, _workspace.Zones, _config), ShutdownPhase.FinalizeLayout, "Background surfaces");

            _search = _lifecycle.Own(new SearchOverlay(_canvas, _wm, winApi, _input, _screens, _overview), ShutdownPhase.ReleaseUi, "Search overlay");
            _ = _dispatcher.Handle;

            _bgTimer = _lifecycle.Own(new Timer { Interval = ReconcileTimerIntervalMs }, ShutdownPhase.Quiesce, "Background timer");
            _bgTimer.Tick += OnBgTick;

            var toggleItem = new ToolStripMenuItem("Enabled", null, OnToggle) { Checked = true };
            var showScreenFixedItem = new ToolStripMenuItem(
                "Show Pinned/Fullscreen While Panning",
                null,
                OnToggleScreenFixedWindowsDuringPan)
            {
                Checked = _config.ShowScreenFixedWindowsDuringPan
            };
            var refreshItem = new ToolStripMenuItem("Refresh", null, OnRefresh);
            var openConfigItem = new ToolStripMenuItem("Open Config Directory", null,
                (_, _) => System.Diagnostics.Process.Start("explorer.exe", AppConfig.ConfigDir));
            var exitItem = new ToolStripMenuItem("Exit", null, OnExit);
            var workspaceItem = new ToolStripMenuItem("Saved Workspace…", null, (_, _) =>
            {
                if (_workspaceWindow == null)
                {
                    _workspaceWindow = new WorkspaceWindow(_workspace);
                    _workspaceWindow.Closed += (_, _) => _workspaceWindow = null;
                    System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(_workspaceWindow);
                }
                _workspaceWindow.Show(); _workspaceWindow.Activate();
            });
            var saveItem = new ToolStripMenuItem("Save Workspace Now", null, (_, _) =>
            {
                if (!_workspace.SaveNow()) MessageBox.Show(_workspace.Status, "Saved workspace");
            });
            var startupItem = new ToolStripMenuItem("Start Canvas at sign-in");
            try { startupItem.Checked = WorkspaceStartup.Enabled(); } catch { }
            startupItem.Click += (_, _) =>
            {
                try { WorkspaceStartup.SetEnabled(!startupItem.Checked); startupItem.Checked = !startupItem.Checked; }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Canvas startup"); }
            };

            var menu = _lifecycle.Own(new ContextMenuStrip(), ShutdownPhase.ReleaseUi, "Tray menu");
            menu.Items.Add(new ToolStripLabel("Canvas Desktop") { Font = new Font("Segoe UI", 9, FontStyle.Bold) });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(toggleItem);
            menu.Items.Add(showScreenFixedItem);
            menu.Items.Add(refreshItem);
            menu.Items.Add(new ToolStripMenuItem("Backgrounds…", null, (_, _) => _backgrounds.Show()));
            menu.Items.Add(new ToolStripMenuItem("Export performance diagnostics...", null, (_, _) =>
            {
                using var dialog = new SaveFileDialog { Filter = "JSON diagnostics|*.json", FileName = "canvas-performance.json" };
                if (dialog.ShowDialog() != DialogResult.OK) return;
                try
                {
                    File.WriteAllText(dialog.FileName, System.Text.Json.JsonSerializer.Serialize(
                        PerformanceDiagnostics.Shared.Snapshot(), new System.Text.Json.JsonSerializerOptions
                        { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
                }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Performance diagnostics"); }
            }));
            var diagnosticPower = _lifecycle.Own(new DiagnosticPowerHistory(),
                ShutdownPhase.Quiesce, "Diagnostic power notifications");
            object CaptureWindowDiagnostics() => new { Workspace = _workspace.WindowDiagnostics(validateNative: false),
                CanvasMode = _overview.CurrentMode.ToString(), Taskbar = _overview.TaskbarDiagnostics,
                Input = _input.Diagnostics, Interaction = _overview.InteractionDiagnostics,
                Power = diagnosticPower.Snapshot(),
                NativeFailures = PerformanceDiagnostics.Shared.RecentFailures() };
            string diagnosticLogs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CanvasWindowComposer", "Logs");
            var windowHistory = _lifecycle.Own(new RollingWindowDiagnostics(new WindowDiagnosticHistoryStore(
                Path.Combine(diagnosticLogs, "WindowHistory"), diagnosticLogs), CaptureWindowDiagnostics,
                cameraMoving: () => _overview.DeferPeriodicMaintenance, log: PlatformLog.Default),
                ShutdownPhase.Quiesce, "Rolling window diagnostics");
            var preserveHistory = new ToolStripMenuItem("Save diagnostic history");
            foreach (int minutes in new[] { 1, 5, 10, 15, 30 })
            {
                var interval = new ToolStripMenuItem(minutes == 1 ? "Last minute" : $"Last {minutes} minutes");
                interval.Click += async (_, _) =>
                {
                    preserveHistory.Enabled = false;
                    try
                    {
                        string path = await windowHistory.PreserveAsync(TimeSpan.FromMinutes(minutes));
                        if (!_lifecycle.IsStopping) _trayIcon?.ShowBalloonTip(10000, "Diagnostic history saved", path, ToolTipIcon.Info);
                    }
                    catch (Exception ex) { if (!_lifecycle.IsStopping) MessageBox.Show(ex.Message, "Window diagnostics"); }
                    finally { if (!_lifecycle.IsStopping) preserveHistory.Enabled = true; }
                };
                preserveHistory.DropDownItems.Add(interval);
            }
            menu.Items.Add(preserveHistory);
            var windowDiagnostics = _lifecycle.Own(new WindowDiagnosticsRecorder(CaptureWindowDiagnostics,
                path => _trayIcon?.ShowBalloonTip(7000, "Window diagnostics saved", path, ToolTipIcon.Info), log: PlatformLog.Default),
                ShutdownPhase.Quiesce, "Window diagnostics recorder");
            menu.Items.Add(new ToolStripMenuItem("Record window diagnostics (15 seconds)", null, (_, _) =>
            {
                try
                {
                    string path = windowDiagnostics.Start(Path.Combine(Environment.GetFolderPath(
                        Environment.SpecialFolder.LocalApplicationData), "CanvasWindowComposer", "Logs"));
                    _trayIcon?.ShowBalloonTip(7000, "Recording window diagnostics",
                        "Try opening the grouped taskbar previews now. Report: " + path, ToolTipIcon.Info);
                }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Window diagnostics"); }
            }));
            _overview.SettingsApplied += () =>
            {
                showScreenFixedItem.Checked = _config.ShowScreenFixedWindowsDuringPan;
            };
            menu.Items.Add(new ToolStripMenuItem("Settings…", null, (_, _) => _overview.ShowSettings()));
            var tutorialMenu = new ToolStripMenuItem("Tutorial");
            tutorialMenu.DropDownItems.Add("Start / resume guided tour", null, (_, _) => _overview.StartGuidedTutorial());
            tutorialMenu.DropDownItems.Add("Restart guided tour", null, (_, _) => _overview.StartGuidedTutorial(restart:true));
            tutorialMenu.DropDownItems.Add("Return to tutorial notes", null, (_, _) => _overview.ShowTutorialNotes());
            var hideTutorial = new ToolStripMenuItem("Hide tutorial notes", null, (_, _) => _overview.HideTutorialNotes());
            tutorialMenu.DropDownItems.Add(hideTutorial);
            tutorialMenu.DropDownOpening += (_, _) => hideTutorial.Enabled = _overview.TutorialNotesVisible;
            menu.Items.Add(tutorialMenu);
            menu.Items.Add(openConfigItem);
            var updateItem = new ToolStripMenuItem("Check for updates…", null, (_, _) => ShowUpdates());
            menu.Items.Add(updateItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(workspaceItem);
            menu.Items.Add(new ToolStripMenuItem("Backpack inventory · I in Canvas", null, (_, _) => _overview.ToggleInventory()));
            menu.Items.Add(new ToolStripMenuItem("Add web resource…", null, (_, _) => WorkspaceInteractionDialogs.WebResourceSettings(IntPtr.Zero, _workspace)));
            menu.Items.Add(new ToolStripMenuItem("Projects…", null, (_, _) => _zoneUi.Show()));
            menu.Items.Add(saveItem);
            menu.Items.Add(new ToolStripMenuItem("Go to temporary area", null, (_, _) => _overview.ShowTemporaryArea()));
            menu.Items.Add(startupItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exitItem);
            CanvasZOrder.RegisterPriorityMenu(menu);

            var icon = CreateIcon();
            // The image is acquired before NotifyIcon but must outlive its disposal.
            _lifecycle.Register(ShutdownPhase.ReleaseUi, "Tray notification resources", () =>
            {
                try { _trayIcon?.Dispose(); }
                finally { icon.Dispose(); }
            });
            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = icon;
            UpdateTrayText();
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.Visible = true;

            _updates = new AppUpdateController(new VelopackUpdateBackend(), _config);
            _lifecycle.Register(ShutdownPhase.Quiesce, "Cancel update requests", _updates.Dispose);
            _lifecycle.Register(ShutdownPhase.ReleaseUi, "Update window", () => _updateWindow?.Dispose());
            _updates.Changed += () =>
            {
                if (_lifecycle.IsStopping) return;
                updateItem.Text = _updates.Available == null ? "Check for updates…" : "Update available…";
                if (_updates.Available is {} release && _notifiedUpdate != release.Version)
                {
                    _notifiedUpdate = release.Version;
                    _trayIcon.ShowBalloonTip(5000, "Canvas update available", $"Version {release.Version} is available. Open Updates from the tray menu.", ToolTipIcon.Info);
                }
            };

            _sessionGuard = _lifecycle.Own(new DesktopSessionGuard(_wm), ShutdownPhase.ReleaseUi, "Crash recovery watchdog");
            _workspace.Start();
            _wm.Reproject();
            // Wait for committed logoff/shutdown. The query can still be cancelled.
            _lifecycle.Register(ShutdownPhase.Quiesce, "Session ended subscription",
                () => Microsoft.Win32.SystemEvents.SessionEnded -= OnSessionEnded);
            Microsoft.Win32.SystemEvents.SessionEnded += OnSessionEnded;
            _lifecycle.CompleteStartup();
            _bgTimer.Start();
            // Run only after the message loop starts, workspace restore and graphics warmup finish.
            _dispatcher.BeginInvoke((Action)(() =>
            {
                if (!_lifecycle.IsStopping && _enabled) _overview.TryStartStartupIntro();
                if (!_lifecycle.IsStopping)
                {
                    windowHistory.Start();
                    _updates.CheckAutomatically(_clock.TickCount64);
                }
            }));
        }
        catch
        {
            // Only acquired resources are registered; keep the original startup exception.
            _lifecycle.Shutdown();
            throw;
        }
    }

    private System.Threading.Tasks.Task<bool>? RequestDesktopPlacement()
    {
        if (!_config.EnableAsyncDesktopHandoff || !_lifecycle.StartupCompleted || _exitRequested || _desktops.HasPendingSwitch) return null;
        var placement = _wm.TryStartDesktopHandoffPlacement();
        PerformanceDiagnostics.Shared.Record(NativeOperationResult.Success(
            placement == null ? "DesktopHandoffPilotFallback" : "DesktopHandoffPilotStarted"));
        return placement;
    }

    private void OnBgTick(object? sender, EventArgs e)
    {
        if (_exitRequested || _lifecycle.IsStopping)
        {
            // Desktop-handoff placement can block normal exit indefinitely. Continue with
            // shutdown after a short grace period instead of leaving Canvas on top.
            if (_deferredExitPending && Environment.TickCount64 >= _deferredExitAt)
            {
                _deferredExitPending = false;
                CompleteExit();
            }
            return;
        }
        _sessionGuard?.Heartbeat();
        if (Program.ShutdownSignal?.WaitOne(0) == true) { OnExit(sender, e); return; }
        _updates?.CheckAutomatically(_clock.TickCount64);
        _desktops.ApplyPendingSwitch();
        if (_desktops.HasPendingSwitch) return;
        ReplayTrayPlacementActions();
        if (_exitRequested) return;
        _wm.Tick();
        _workspace.Tick(cameraMoving: _overview.DeferPeriodicMaintenance);
        _backgrounds.Tick();
    }

    private void OnToggle(object? sender, EventArgs e)
    {
        _enabled = !_enabled;
        _input.Enabled = _enabled;
        _backgrounds.SetEnabled(_enabled);
        if (!_enabled)
        {
            _overview.CancelStartupIntro();
            _overview.CancelInertia();
        }

        if (sender is ToolStripMenuItem item)
            item.Checked = _enabled;

        UpdateTrayText();
    }

    private void OnRefresh(object? sender, EventArgs e)
    {
        if (_exitRequested || _lifecycle.IsStopping) return;
        if (HandoffBlocksTrayPlacement) _refreshAfterHandoff = true;
        else _wm.RefreshAllWindows();
    }

    private void ReplayTrayPlacementActions()
    {
        if (HandoffBlocksTrayPlacement) return;
        if (_updateRestartAfterHandoff is { } apply)
        {
            _updateRestartAfterHandoff = null;
            if (_updates?.ApplyAfterExit == apply) CompleteUpdateRestart(apply);
        }
        if (!_exitRequested && _refreshAfterHandoff)
        {
            _refreshAfterHandoff = false;
            OnRefresh(this, EventArgs.Empty);
        }
    }

    private void OnToggleScreenFixedWindowsDuringPan(object? sender, EventArgs e)
    {
        bool enabled = !_config.ShowScreenFixedWindowsDuringPan;
        _config.SetShowScreenFixedWindowsDuringPan(enabled);

        if (sender is ToolStripMenuItem item)
            item.Checked = enabled;

        _overview.RefreshConfig();
    }

    private void OnExit(object? sender, EventArgs e)
    {
        if (_exitRequested || _lifecycle.IsStopping) return;
        _exitRequested = true;
        // The reservation may still own native placement. Let its UI completion
        // unwind before closing the overview and restoring the real windows.
        if (_wm.TryDeferShutdownForDesktopPlacement(() => _dispatcher.BeginInvoke((Action)CompleteExit)))
        {
            _deferredExitPending = true;
            _deferredExitAt = Environment.TickCount64 + 3000;
            return;
        }
        CompleteExit();
    }

    private void CompleteExit()
    {
        _deferredExitPending = false;
        Shutdown();
        ExitThread();
    }

    private void ShowUpdates()
    {
        if (_updates == null || _lifecycle.IsStopping) return;
        if (_updateWindow == null)
        {
            _updateWindow = new UpdateWindow(_updates, _config, RequestUpdateRestart);
            _updateWindow.FormClosed += (_, _) => _updateWindow = null;
        }
        _updateWindow.Show(); _updateWindow.Activate();
    }

    private void RequestUpdateRestart()
    {
        if (_updates?.ApplyAfterExit is not {} apply || _exitRequested || _lifecycle.IsStopping) return;
        if (HandoffBlocksTrayPlacement)
        {
            _updateRestartAfterHandoff = apply;
            return;
        }
        _updateRestartAfterHandoff = null;
        CompleteUpdateRestart(apply);
    }

    private void CompleteUpdateRestart(Action apply)
    {
        // Leave the running session intact if the user has unfinished editing or saving fails.
        if (!_backgrounds.PrepareForUpdate(out var message) || !_overview.PrepareForUpdate(out message) || !_workspace.SaveNow())
        {
            MessageBox.Show(message ?? _workspace.Status ?? "The workspace could not be saved. The update will wait.", "Canvas update");
            return;
        }
        _pendingUpdate = apply;
        OnExit(this, EventArgs.Empty);
    }

    internal void SchedulePendingUpdate()
    {
        if (_pendingUpdate == null) return;
        if (!AppUpdateHandoff.TrySchedule(_lifecycle, _pendingUpdate))
            ApplicationErrorDialog.ShowError(new InvalidOperationException("The update was not installed because shutdown or desktop recovery failed. Restart Canvas normally and check the log."), "Update postponed", true);
        _pendingUpdate = null;
    }

    private void Shutdown()
    {
        _lifecycle.Shutdown();
        if (_lifecycle.Failures.Count > 0) Environment.ExitCode = 1;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Shutdown();
        base.Dispose(disposing);
    }

    private void OnSessionEnded(object sender, Microsoft.Win32.SessionEndedEventArgs e)
    {
        // SystemEvents may arrive off-thread; marshal onto the WinForms thread.
        if (_lifecycle.IsStopping || !_dispatcher.IsHandleCreated || _dispatcher.IsDisposed) return;
        try { _dispatcher.Invoke(() => OnExit(this, EventArgs.Empty)); }
        catch (InvalidOperationException) when (_lifecycle.IsStopping || _dispatcher.IsDisposed) { }
    }

    private void OnWorkspaceSaveStateChanged()
    {
        if (_lifecycle.IsStopping) return;
        UpdateTrayText();
        bool failing = _workspace.AutosaveFailing;
        if (failing && !_autosaveWarningShown)
        {
            // One popup per failure episode, not one per failed attempt.
            _autosaveWarningShown = true;
            string message = (_workspace.Status ?? "The workspace could not be saved.")
                + Environment.NewLine + Environment.NewLine + "Log: " + LogPath;
            void ShowPopup()
            {
                if (_lifecycle.IsStopping) return;
                MessageBox.Show(message, "Canvas autosave is failing", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            if (_dispatcher.IsHandleCreated && !_dispatcher.IsDisposed)
                _dispatcher.BeginInvoke((Action)ShowPopup);
            else
                ShowPopup();
        }
        else if (!failing) _autosaveWarningShown = false;
    }

    private void UpdateTrayText()
    {
        string text = _enabled ? "Canvas Desktop - Middle-click drag to pan" : "Canvas Desktop - Disabled";
        if (_workspace.AutosaveFailing) text += " (autosave failing)";
        _trayIcon.Text = text;
    }

    private static Icon CreateIcon()
    {
        using var bmp = new Bitmap(TrayIconSizePx, TrayIconSizePx);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using var pen = new Pen(Color.White, IconLineWidth);
        int cx = TrayIconSizePx / 2;
        int cy = TrayIconSizePx / 2;
        int len = IconArrowLength;
        int arrow = IconArrowHead;

        g.DrawLine(pen, cx - len, cy, cx + len, cy);
        g.DrawLine(pen, cx - len, cy, cx - len + arrow, cy - arrow);
        g.DrawLine(pen, cx - len, cy, cx - len + arrow, cy + arrow);
        g.DrawLine(pen, cx + len, cy, cx + len - arrow, cy - arrow);
        g.DrawLine(pen, cx + len, cy, cx + len - arrow, cy + arrow);

        g.DrawLine(pen, cx, cy - len, cx, cy + len);
        g.DrawLine(pen, cx, cy - len, cx - arrow, cy - len + arrow);
        g.DrawLine(pen, cx, cy - len, cx + arrow, cy - len + arrow);
        g.DrawLine(pen, cx, cy + len, cx - arrow, cy + len - arrow);
        g.DrawLine(pen, cx, cy + len, cx + arrow, cy + len - arrow);

        IntPtr handle = bmp.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally { PInvoke.DestroyIcon((HICON)handle); }
    }

    internal static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasWindowComposer", "Logs", "canvas_debug.log");

    internal static void Log(string msg)
        => TryLog(msg);

    /// <summary>The platform layer's diagnostics writer, installed once at construction.</summary>
    private sealed class PlatformLogSink : IPlatformLog
    {
        public void Write(string message) => Log(message);
    }

    internal static bool TryLog(string msg)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!); File.AppendAllText(LogPath, $"[{DateTimeOffset.Now:O}] {msg}\n"); return true; }
        catch { return false; }
    }
}

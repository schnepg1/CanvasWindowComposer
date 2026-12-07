using System;
using System.Collections.Generic;
using System.IO;
using CanvasDesktop.Ai.Guidian;
using CanvasDesktop.Dictation;

namespace CanvasDesktop.Hosting;

/// <summary>
/// User-toggleable feature flags. Implementations may be backed by a config
/// file (<see cref="AppConfig"/>) or a fake (tests).
/// </summary>
internal interface IAppConfig
{
    bool DisableSearch { get; }
    bool DisableAltPan { get; }
    bool DisableGreedyDraw { get; }
    bool EnableAutomaticMinimization => false;
    bool EnableFlipRendering => false;
    bool LowQualityMode => false;
    bool SimplifyWindowCardsDuringMotion => false;
    bool ShowTaskbarInCanvas => true;
    bool AnimateWindowNavigation => true;
    double FlightDurationSeconds => 3.0;
    double FlightCruisingScale => 1.0;
    string FlightProfile => "Helicopter";
    double FlightFullDurationDistance => WindowNavigationFlight.DefaultFullDurationDistance;
    double FlightFullClimbDistance => WindowNavigationFlight.DefaultFullClimbDistance;
    bool DesktopPanMomentum => true;
    bool CanvasPanMomentum => true;
    bool SmoothZoom => true;
    bool ZoomAcceleration => true;
    bool EnableStartupIntro => true;
    bool ReduceStartupMotion => false;
    double SelectionRadius => 1200;
    bool ShowScreenFixedWindowsDuringPan { get; }

    /// <summary>
    /// When true, Alt+Q is not registered as a global hotkey, leaving it
    /// available to other apps. The overview can still be opened via the
    /// middle-click drag pan flow.
    /// </summary>
    bool DisableZoomHotkey { get; }
    bool EnableShortcutZoomOut => true;
    double ShortcutZoomOutAmount => OverviewZoomDefaults.ShortcutZoomOutAmount;
    bool EnableShortcutFlight => true;
    double ShortcutFlightDuration => OverviewZoomDefaults.DefaultShortcutFlightDuration;

    /// <summary>
    /// When false (default), raw mouse deltas are passed through Windows'
    /// pointer acceleration curve before being applied to the canvas, so pan
    /// speed matches cursor speed and the cursor stays anchored to the same
    /// pixel of any window thumbnail under it. When true, raw HID deltas go
    /// to the canvas directly (1 mouse count = 1 canvas pixel) — useful if
    /// you've turned off "Enhance pointer precision" and want truly linear pan.
    /// </summary>
    bool DisableMouseCurve { get; }
    bool EnableLivePreviewsTier => true;
    bool EnableDetailedCardsTier => true;
    bool EnableSimpleCardsTier => true;
    bool EnableCanvasPeek => true;
    int CanvasPeekDelayMs => AppConfig.DefaultCanvasPeekDelayMs;
    double OverviewCardEnterZoom => OverviewZoomDefaults.CardEnter;
    double OverviewCardExitZoom => OverviewZoomDefaults.CardExit;
    double OverviewSimpleCardEnterZoom => OverviewZoomDefaults.SimpleCardEnter;
    double OverviewSimpleCardExitZoom => OverviewZoomDefaults.SimpleCardExit;
    double MaximumZoom => OverviewZoomDefaults.MaximumZoom;
    long OverviewCardImageBudgetBytes => OverviewZoomDefaults.DefaultCardImageBudgetBytes;
    int OverviewCardImageMaxCount => OverviewZoomDefaults.DefaultCardImageMaxCount;
    string DictationServerUrl => DictationDefaults.DefaultBaseUrl;
    string GuidianIssuerBase => GuidianOptions.DevelopmentIssuer;
    bool GuidianShowFocusedTask => true;
    string SkillLibraryPath => AppConfig.DefaultSkillLibraryPath;
    bool AutoImportExternalSkills => true;
    bool DictationAutoStart => true;
    string DictationLaunchCommand => string.Empty;
    string DictationWorkingDirectory => string.Empty;
    int DictationBootTimeoutSeconds => DictationBootOptions.DefaultTimeoutSeconds;
}

/// <summary>
/// Reads configuration from %APPDATA%/CanvasWindowComposer/config.ini and
/// reloads on file change. Creates a default config file if it doesn't exist.
/// </summary>
internal sealed class AppConfig : IAppConfig, IDisposable
{
    internal const int DefaultCanvasPeekDelayMs = 1000;
    internal const int MinimumCanvasPeekDelayMs = 300;
    internal const int MaximumCanvasPeekDelayMs = 3000;

    public static readonly string ConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "CanvasWindowComposer");

    public static string DefaultSkillLibraryPath => Path.Combine(ConfigDir, "skills");

    private readonly string _configPath;
    private readonly string _defaultSkillLibraryPath;
    private const long ReloadDebounceMs = 200;

    private readonly IClock _clock;
    private FileSystemWatcher? _watcher;
    private readonly object _watcherGate = new();
    private bool _disposed;
    private long _lastReloadTick;

    public double SelectionRadius { get; private set; } = 1200;
    public bool DisableSearch { get; private set; }
    public bool DisableAltPan { get; private set; }
    public bool DisableGreedyDraw { get; private set; } = true;
    public bool EnableAutomaticMinimization { get; private set; }
    public bool EnableFlipRendering { get; private set; }
    public bool EnableAsyncDesktopHandoff { get; private set; }
    public bool LowQualityMode { get; private set; }
    public bool SimplifyWindowCardsDuringMotion { get; private set; }
    public bool ShowTaskbarInCanvas { get; private set; } = true;
    public bool AnimateWindowNavigation { get; private set; } = true;
    public double FlightDurationSeconds { get; private set; } = 3.0;
    public double FlightCruisingScale { get; private set; } = 1.0;
    public string FlightProfile { get; private set; } = "Helicopter";
    public double FlightFullDurationDistance { get; private set; } = WindowNavigationFlight.DefaultFullDurationDistance;
    public double FlightFullClimbDistance { get; private set; } = WindowNavigationFlight.DefaultFullClimbDistance;
    public bool DesktopPanMomentum { get; private set; } = true;
    public bool CanvasPanMomentum { get; private set; } = true;
    public bool SmoothZoom { get; private set; } = true;
    public bool ZoomAcceleration { get; private set; } = true;
    public bool EnableStartupIntro { get; private set; } = true;
    public bool ReduceStartupMotion { get; private set; }
    public bool ShowScreenFixedWindowsDuringPan { get; private set; } = true;
    public bool DisableMouseCurve { get; private set; }
    public bool DisableZoomHotkey { get; private set; }
    public bool EnableShortcutZoomOut { get; private set; } = true;
    public double ShortcutZoomOutAmount { get; private set; } = OverviewZoomDefaults.ShortcutZoomOutAmount;
    public bool EnableShortcutFlight { get; private set; } = true;
    public double ShortcutFlightDuration { get; private set; } = OverviewZoomDefaults.DefaultShortcutFlightDuration;
    public bool CheckForUpdates { get; private set; } = true;
    public string UpdateChannel { get; private set; } = "stable";
    public bool HasUpdateChannel { get; private set; }
    public bool EnableLivePreviewsTier { get; private set; } = true;
    public bool EnableDetailedCardsTier { get; private set; } = true;
    public bool EnableSimpleCardsTier { get; private set; } = true;
    public bool EnableCanvasPeek { get; private set; } = true;
    public int CanvasPeekDelayMs { get; private set; } = DefaultCanvasPeekDelayMs;
    public double OverviewCardEnterZoom { get; private set; } = OverviewZoomDefaults.CardEnter;
    public double OverviewCardExitZoom { get; private set; } = OverviewZoomDefaults.CardExit;
    public double OverviewSimpleCardEnterZoom { get; private set; } = OverviewZoomDefaults.SimpleCardEnter;
    public double OverviewSimpleCardExitZoom { get; private set; } = OverviewZoomDefaults.SimpleCardExit;
    public double MaximumZoom { get; private set; } = OverviewZoomDefaults.MaximumZoom;
    public string DictationServerUrl { get; private set; } = DictationDefaults.DefaultBaseUrl;
    public string GuidianIssuerBase { get; private set; } = GuidianOptions.DevelopmentIssuer;
    public bool GuidianShowFocusedTask { get; private set; } = true;
    public string SkillLibraryPath { get; private set; }
    public bool AutoImportExternalSkills { get; private set; } = true;
    public bool DictationAutoStart { get; private set; } = true;
    public string DictationLaunchCommand { get; private set; } = string.Empty;
    public string DictationWorkingDirectory { get; private set; } = string.Empty;
    public int DictationBootTimeoutSeconds { get; private set; } = DictationBootOptions.DefaultTimeoutSeconds;

    public AppConfig(IClock? clock = null, string? directory = null)
    {
        _clock = clock ?? SystemClock.Instance;
        string baseDir = string.IsNullOrWhiteSpace(directory) ? ConfigDir : Path.GetFullPath(directory);
        _configPath = Path.Combine(baseDir, "config.ini");
        _defaultSkillLibraryPath = Path.Combine(baseDir, "skills");
        SkillLibraryPath = _defaultSkillLibraryPath;
    }

    public void Load()
    {
        lock (_watcherGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!File.Exists(_configPath))
            {
                WriteDefault();
                return;
            }

            var values = ParseIni(_configPath);

            SelectionRadius = values.TryGetValue("SelectionRadius",out var radius) && double.TryParse(radius,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var parsed) && double.IsFinite(parsed) && parsed>=1 && parsed<=100000 ? parsed : 1200;
            DisableSearch = GetBool(values, "DisableSearch", defaultValue: false);
            DisableAltPan = GetBool(values, "DisableAltPan", defaultValue: false);
            DisableGreedyDraw = GetBool(values, "DisableGreedyDraw", defaultValue: true);
            EnableAutomaticMinimization = GetBool(values, "EnableAutomaticMinimization", defaultValue: false);
            EnableFlipRendering = GetBool(values, "EnableFlipRendering", defaultValue: false);
            EnableAsyncDesktopHandoff = GetBool(values, "EnableAsyncDesktopHandoff", defaultValue: false);
            LowQualityMode = GetBool(values, "LowQualityMode", defaultValue: false);
            SimplifyWindowCardsDuringMotion = GetBool(values, "SimplifyWindowCardsDuringMotion", defaultValue: false);
            ShowTaskbarInCanvas = GetBool(values, "ShowTaskbarInCanvas", defaultValue: true);
            AnimateWindowNavigation = GetBool(values, "AnimateWindowNavigation", defaultValue: true);
            FlightDurationSeconds = GetDouble(values, "FlightDurationSeconds", 3.0, min: 0.5, max: 10.0);
            FlightCruisingScale = GetDouble(values, "FlightCruisingScale", 1.0, min: 0.4, max: 2.5);
            FlightProfile = values.TryGetValue("FlightProfile", out var flightProfile) && !string.IsNullOrWhiteSpace(flightProfile) ? flightProfile : "Helicopter";
            FlightFullDurationDistance = GetDouble(values, "FlightFullDurationDistance", WindowNavigationFlight.DefaultFullDurationDistance,
                WindowNavigationFlight.MinimumRampDistance, WindowNavigationFlight.MaximumRampDistance);
            FlightFullClimbDistance = GetDouble(values, "FlightFullClimbDistance", WindowNavigationFlight.DefaultFullClimbDistance,
                WindowNavigationFlight.MinimumRampDistance, WindowNavigationFlight.MaximumRampDistance);
            DesktopPanMomentum = GetBool(values, "DesktopPanMomentum", defaultValue: true);
            CanvasPanMomentum = GetBool(values, "CanvasPanMomentum", defaultValue: true);
            SmoothZoom = GetBool(values, "SmoothZoom", defaultValue: true);
            ZoomAcceleration = GetBool(values, "ZoomAcceleration", defaultValue: true);
            EnableStartupIntro = GetBool(values, "EnableStartupIntro", defaultValue: true);
            ReduceStartupMotion = GetBool(values, "ReduceStartupMotion", defaultValue: false);
            ShowScreenFixedWindowsDuringPan = GetBool(values, "ShowScreenFixedWindowsDuringPan", defaultValue: true);
            DisableMouseCurve = GetBool(values, "DisableMouseCurve", defaultValue: false);
            DisableZoomHotkey = GetBool(values, "DisableZoomHotkey", defaultValue: false);
            EnableShortcutZoomOut = GetBool(values, "EnableShortcutZoomOut", defaultValue: true);
            ShortcutZoomOutAmount = GetDouble(values, "ShortcutZoomOutAmount", OverviewZoomDefaults.ShortcutZoomOutAmount, min: 0, max: 0.80);
            EnableShortcutFlight = GetBool(values, "EnableShortcutFlight", defaultValue: true);
            ShortcutFlightDuration = GetDouble(values, "ShortcutFlightDuration", OverviewZoomDefaults.DefaultShortcutFlightDuration,
                min: OverviewZoomDefaults.MinimumShortcutFlightDuration, max: OverviewZoomDefaults.MaximumShortcutFlightDuration);
            CheckForUpdates = GetBool(values, "CheckForUpdates", defaultValue: true);
            UpdateChannel = values.TryGetValue("UpdateChannel", out var channel) && channel == "preview" ? "preview" : "stable";
            HasUpdateChannel = channel is "stable" or "preview";
            EnableLivePreviewsTier = GetBool(values, "EnableLivePreviewsTier", defaultValue: true);
            EnableDetailedCardsTier = GetBool(values, "EnableDetailedCardsTier", defaultValue: true);
            EnableSimpleCardsTier = GetBool(values, "EnableSimpleCardsTier", defaultValue: true);
            EnableCanvasPeek = GetBool(values, "EnableCanvasPeek", defaultValue: true);
            CanvasPeekDelayMs = values.TryGetValue("CanvasPeekDelayMs", out var delay)
                && int.TryParse(delay, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int parsedDelay)
                ? Math.Clamp(parsedDelay, MinimumCanvasPeekDelayMs, MaximumCanvasPeekDelayMs)
                : DefaultCanvasPeekDelayMs;
            OverviewCardEnterZoom = GetDouble(values, "OverviewCardEnterZoom", defaultValue: OverviewZoomDefaults.CardEnter, min: 0.05, max: 2.0);
            OverviewCardExitZoom = GetDouble(values, "OverviewCardExitZoom", defaultValue: OverviewZoomDefaults.CardExit, min: 0.05, max: 2.0);
            OverviewSimpleCardEnterZoom = GetDouble(values, "OverviewSimpleCardEnterZoom", defaultValue: OverviewZoomDefaults.SimpleCardEnter, min: 0.01, max: 1.0);
            OverviewSimpleCardExitZoom = GetDouble(values, "OverviewSimpleCardExitZoom", defaultValue: OverviewZoomDefaults.SimpleCardExit, min: 0.01, max: 1.0);
            MaximumZoom = GetDouble(values, "MaximumZoom", defaultValue: OverviewZoomDefaults.MaximumZoom, min: OverviewZoomDefaults.MagnifierMin, max: OverviewZoomDefaults.MagnifierMax);
            DictationServerUrl = values.TryGetValue("DictationServerUrl", out var dictationServerUrl)
                ? DictationDefaults.NormalizeOrDefault(dictationServerUrl)
                : DictationDefaults.DefaultBaseUrl;
            SkillLibraryPath = values.TryGetValue("SkillLibraryPath", out var skillLibPath) && !string.IsNullOrWhiteSpace(skillLibPath)
                ? Path.GetFullPath(Environment.ExpandEnvironmentVariables(skillLibPath))
                : _defaultSkillLibraryPath;
            GuidianIssuerBase = values.TryGetValue("GuidianIssuerBase", out var guidianIssuer)
                ? GuidianOptions.Normalize(guidianIssuer)
                : GuidianOptions.DevelopmentIssuer;
            GuidianShowFocusedTask = GetBool(values, "GuidianShowFocusedTask", defaultValue: true);
            AutoImportExternalSkills = GetBool(values, "AutoImportExternalSkills", defaultValue: true);
            DictationAutoStart = GetBool(values, "DictationAutoStart", defaultValue: true);
            DictationLaunchCommand = values.TryGetValue("DictationLaunchCommand", out var launchCmd) ? launchCmd.Trim() : string.Empty;
            DictationWorkingDirectory = values.TryGetValue("DictationWorkingDirectory", out var workDir) ? workDir.Trim() : string.Empty;
            DictationBootTimeoutSeconds = values.TryGetValue("DictationBootTimeoutSeconds", out var timeoutStr)
                && int.TryParse(timeoutStr, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out int parsedTimeout)
                ? Math.Clamp(parsedTimeout, DictationBootOptions.MinimumTimeoutSeconds, DictationBootOptions.MaximumTimeoutSeconds)
                : DictationBootOptions.DefaultTimeoutSeconds;
        }
    }

    public string EnsureSkillLibraryDirectory()
    {
        string path;
        lock (_watcherGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            path = SkillLibraryPath;
        }
        Directory.CreateDirectory(path);
        return path;
    }

    public void SetSkillLibraryPath(string? path)
    {
        lock (_watcherGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            string resolved = string.IsNullOrWhiteSpace(path)
                ? _defaultSkillLibraryPath
                : Path.GetFullPath(Environment.ExpandEnvironmentVariables(path));
            WriteStrings(new(StringComparer.OrdinalIgnoreCase) { ["SkillLibraryPath"] = resolved });
            SkillLibraryPath = resolved;
        }
    }

    public void SetAutoImportExternalSkills(bool enabled)
    {
        lock (_watcherGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            WriteBool("AutoImportExternalSkills", enabled);
            AutoImportExternalSkills = enabled;
        }
    }

    public void SetGuidianIssuerBase(string? issuer)
    {
        lock (_watcherGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            string normalized = GuidianOptions.Normalize(issuer);
            WriteStrings(new(StringComparer.OrdinalIgnoreCase) { ["GuidianIssuerBase"] = normalized });
            GuidianIssuerBase = normalized;
        }
    }

    public void SetGuidianShowFocusedTask(bool enabled)
    {
        lock (_watcherGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            WriteBool("GuidianShowFocusedTask", enabled);
            GuidianShowFocusedTask = enabled;
        }
    }

    public void SetShowScreenFixedWindowsDuringPan(bool value)
    {
        lock (_watcherGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            WriteBool("ShowScreenFixedWindowsDuringPan", value);
            ShowScreenFixedWindowsDuringPan = value;
        }
    }

    public void SetSelectionRadius(double radius)
    {
        if (!double.IsFinite(radius) || radius<1 || radius>100000) throw new ArgumentOutOfRangeException(nameof(radius));
        lock (_watcherGate)
        {
            ObjectDisposedException.ThrowIf(_disposed,this);
            WriteStrings(new(StringComparer.OrdinalIgnoreCase) { ["SelectionRadius"]=radius.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            SelectionRadius=radius;
        }
    }

    public void SetUpdates(bool enabled, string channel)
    {
        if (channel is not ("stable" or "preview")) throw new ArgumentException("Choose stable or preview updates.", nameof(channel));
        lock (_watcherGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            WriteStrings(new(StringComparer.OrdinalIgnoreCase) { ["CheckForUpdates"] = enabled ? "true" : "false", ["UpdateChannel"] = channel });
            CheckForUpdates = enabled; UpdateChannel = channel; HasUpdateChannel = true;
        }
    }

    public CanvasPreferences Preferences
    {
        get
        {
            lock (_watcherGate) return new(!DisableSearch, !DisableAltPan, !DisableZoomHotkey,
                !DisableMouseCurve, ShowScreenFixedWindowsDuringPan, !DisableGreedyDraw,
                EnableAutomaticMinimization, EnableFlipRendering, EnableStartupIntro, ReduceStartupMotion, LowQualityMode,
                EnableLivePreviewsTier, EnableDetailedCardsTier, EnableSimpleCardsTier,
                OverviewCardEnterZoom, OverviewCardExitZoom, OverviewSimpleCardEnterZoom, OverviewSimpleCardExitZoom, ShowTaskbarInCanvas, AnimateWindowNavigation, DesktopPanMomentum, CanvasPanMomentum, EnableShortcutZoomOut, ShortcutZoomOutAmount,
                EnableCanvasPeek, CanvasPeekDelayMs, SmoothZoom, MaximumZoom,
                ZoomAcceleration, FlightDurationSeconds, FlightCruisingScale, FlightProfile, FlightFullDurationDistance, FlightFullClimbDistance,
                SimplifyWindowCardsDuringMotion, EnableAsyncDesktopHandoff, EnableShortcutFlight, ShortcutFlightDuration, DictationServerUrl,
                DictationAutoStart, DictationLaunchCommand, DictationWorkingDirectory, DictationBootTimeoutSeconds);
        }
    }

    public void SavePreferences(CanvasPreferences preferences)
    {
        lock (_watcherGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            WriteStrings(new(StringComparer.OrdinalIgnoreCase)
            {
                ["DisableSearch"] = (!preferences.Search).ToString().ToLowerInvariant(),
                ["DisableAltPan"] = (!preferences.AltPan).ToString().ToLowerInvariant(),
                ["DisableZoomHotkey"] = (!preferences.ZoomHotkey).ToString().ToLowerInvariant(),
                ["EnableShortcutZoomOut"] = preferences.ShortcutZoomOut.ToString().ToLowerInvariant(),
                ["ShortcutZoomOutAmount"] = preferences.ShortcutZoomOutAmount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                ["EnableShortcutFlight"] = preferences.ShortcutFlight.ToString().ToLowerInvariant(),
                ["ShortcutFlightDuration"] = preferences.ShortcutFlightDuration.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                ["DisableMouseCurve"] = (!preferences.MouseCurve).ToString().ToLowerInvariant(),
                ["ShowScreenFixedWindowsDuringPan"] = preferences.ScreenFixedWindows.ToString().ToLowerInvariant(),
                ["DisableGreedyDraw"] = (!preferences.ClipOffscreen).ToString().ToLowerInvariant(),
                ["EnableAutomaticMinimization"] = preferences.AutomaticMinimization.ToString().ToLowerInvariant(),
                ["EnableFlipRendering"] = preferences.FlipRendering.ToString().ToLowerInvariant(),
                ["EnableAsyncDesktopHandoff"] = preferences.AsyncDesktopHandoff.ToString().ToLowerInvariant(),
                ["EnableStartupIntro"] = preferences.StartupIntro.ToString().ToLowerInvariant(),
                ["ReduceStartupMotion"] = preferences.ReducedIntroMotion.ToString().ToLowerInvariant(),
                ["LowQualityMode"] = preferences.LowQualityMode.ToString().ToLowerInvariant(),
                ["SimplifyWindowCardsDuringMotion"] = preferences.SimplifyWindowCardsDuringMotion.ToString().ToLowerInvariant(),
                ["ShowTaskbarInCanvas"] = preferences.ShowTaskbarInCanvas.ToString().ToLowerInvariant(),
                ["AnimateWindowNavigation"] = preferences.AnimateWindowNavigation.ToString().ToLowerInvariant(),
                ["DesktopPanMomentum"] = preferences.DesktopPanMomentum.ToString().ToLowerInvariant(),
                ["CanvasPanMomentum"] = preferences.CanvasPanMomentum.ToString().ToLowerInvariant(),
                ["SmoothZoom"] = preferences.SmoothZoom.ToString().ToLowerInvariant(),
                ["ZoomAcceleration"] = preferences.ZoomAcceleration.ToString().ToLowerInvariant(),
                ["EnableLivePreviewsTier"] = preferences.LivePreviewsTier.ToString().ToLowerInvariant(),
                ["EnableDetailedCardsTier"] = preferences.DetailedCardsTier.ToString().ToLowerInvariant(),
                ["EnableSimpleCardsTier"] = preferences.SimpleCardsTier.ToString().ToLowerInvariant(),
                ["EnableCanvasPeek"] = preferences.EnableCanvasPeek.ToString().ToLowerInvariant(),
                ["CanvasPeekDelayMs"] = Math.Clamp(preferences.CanvasPeekDelayMs, MinimumCanvasPeekDelayMs, MaximumCanvasPeekDelayMs)
                    .ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["OverviewCardEnterZoom"] = preferences.CardEnterZoom.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                ["OverviewCardExitZoom"] = preferences.CardExitZoom.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                ["OverviewSimpleCardEnterZoom"] = preferences.SimpleCardEnterZoom.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                ["OverviewSimpleCardExitZoom"] = preferences.SimpleCardExitZoom.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                ["MaximumZoom"] = preferences.MaximumZoom.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                ["FlightDurationSeconds"] = preferences.FlightDurationSeconds.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                ["FlightCruisingScale"] = preferences.FlightCruisingScale.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                ["FlightProfile"] = preferences.FlightProfile,
                ["FlightFullDurationDistance"] = preferences.FlightFullDurationDistance.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                ["FlightFullClimbDistance"] = preferences.FlightFullClimbDistance.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                ["DictationServerUrl"] = DictationDefaults.NormalizeOrDefault(preferences.DictationServerUrl),
                ["DictationAutoStart"] = preferences.DictationAutoStart.ToString().ToLowerInvariant(),
                ["DictationLaunchCommand"] = preferences.DictationLaunchCommand ?? string.Empty,
                ["DictationWorkingDirectory"] = preferences.DictationWorkingDirectory ?? string.Empty,
                ["DictationBootTimeoutSeconds"] = Math.Clamp(
                    preferences.DictationBootTimeoutSeconds <= 0 ? DictationBootOptions.DefaultTimeoutSeconds : preferences.DictationBootTimeoutSeconds,
                    DictationBootOptions.MinimumTimeoutSeconds,
                    DictationBootOptions.MaximumTimeoutSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
            Load();
        }
    }

    /// <summary>Watch config.ini for changes and reload automatically.</summary>
    public void StartObservingChanges()
    {
        lock (_watcherGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_watcher != null) return;
            string directory = Path.GetDirectoryName(Path.GetFullPath(_configPath))!;
            Directory.CreateDirectory(directory);

            _watcher = new FileSystemWatcher(directory, "config.ini")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime
            };

            _watcher.Changed += OnConfigFileChanged;
            _watcher.Created += OnConfigFileChanged;
            try { _watcher.EnableRaisingEvents = true; }
            catch { _watcher.Dispose(); _watcher = null; throw; }
        }
    }

    private void OnConfigFileChanged(object sender, FileSystemEventArgs e)
    {
        lock (_watcherGate)
        {
            if (_disposed) return; // A callback may already be queued during disposal.
            long now = _clock.TickCount64;
            if (now - _lastReloadTick < ReloadDebounceMs) return;
            _lastReloadTick = now;

            try { Load(); }
            catch { }
        }
    }

    public void Dispose()
    {
        lock (_watcherGate)
        {
            if (_disposed) return;
            _disposed = true;
            var watcher = _watcher;
            _watcher = null;
            if (watcher == null) return;
            watcher.Changed -= OnConfigFileChanged;
            watcher.Created -= OnConfigFileChanged;
            watcher.Dispose();
        }
    }

    private void WriteDefault()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_configPath))!);
        File.WriteAllText(_configPath,
@"[CanvasWindowComposer]
; All flags below are commented out and set to their default values.
; Uncomment a line and flip to true to opt out of the feature.

; Disable Alt+S window search
;DisableSearch=false

; Disable Alt+middle-click pan over windows
;DisableAltPan=false

; Disable SetWindowRgn clipping for off-screen windows
; Retains Alt-Tab and taskbar thumbnails at expense of performance
; Default on - with clipping enabled, you might see gray windows,
; if this app terminates unexpectedly
;DisableGreedyDraw=true

; Experimental: minimize eligible off-screen windows after capturing a preview
; Restores without activation on approach; unsupported captures retain current behavior
;EnableAutomaticMinimization=false

; Experimental flip-model rendering; restart Canvas after changing
; Keep disabled until DWM thumbnails and layered overlays are visually validated
;EnableFlipRendering=false
;EnableAsyncDesktopHandoff=false

; Simple overview grid without the animated nebula or decorative effects
; Applies immediately from Settings; normal visual quality remains the default
;LowQualityMode=false
;SimplifyWindowCardsDuringMotion=false

; Keep the real Windows taskbar visible and clickable in canvas view
; Windows taskbar auto-hide is still respected
;ShowTaskbarInCanvas=true

; Animate Alt+Tab and taskbar navigation within canvas view; false jumps immediately
;AnimateWindowNavigation=true

; Continue gliding after releasing a pan gesture; independent of visual quality
; False stops on release while dragging still follows the pointer
;DesktopPanMomentum=true
;CanvasPanMomentum=true

; Smoothly interpolate canvas zoom when scrolling or using zoom hotkeys
;SmoothZoom=true

; Accelerate zoom velocity during rapid wheel flicking
; Turn off to use uniform, constant-speed zoom steps
;ZoomAcceleration=true

; Show pinned, maximized/fullscreen, and supported screen-fixed panels while panning
;ShowScreenFixedWindowsDuringPan=true

; Disable Windows pointer acceleration curve on pan deltas
; (default off = curve on, pan tracks cursor; on = raw HID deltas)
;DisableMouseCurve=false

; Cinematic overview reveal at app startup; click, scroll, or press a key to skip
;EnableStartupIntro=true

; Use a short stationary title fade instead of the startup camera flight
; Windows animation preferences are also respected
;ReduceStartupMotion=false

; Radius for explicit camera-proximity selection, in world/canvas units (1..100000)
;SelectionRadius=1200

; Installed builds check for updates without downloading or restarting automatically
;CheckForUpdates=true
;UpdateChannel=stable

; Disable the Alt+Q overview/zoom global hotkey
; (frees Alt+Q for other apps; the overview is still reachable via pan)
;DisableZoomHotkey=false

; Zoom out immediately when Alt+Q opens canvas view (amount: 0.00..0.80)
;EnableShortcutZoomOut=true
;ShortcutZoomOutAmount=0.15

; Smoothly animate camera flight on Alt+Q (liftoff when opening, landing when closing)
;EnableShortcutFlight=true
; Duration in seconds of the Alt+Q camera flight (0.20..5.00)
;ShortcutFlightDuration=1.00

; Maximum zoom level in canvas overview (1.0 = 100%, 2.0 = 200%, up to 5.0 = 500% magnifier)
;MaximumZoom=1.00

; Overview tiers (optionally disable any tier)
;EnableLivePreviewsTier=true
;EnableDetailedCardsTier=true
;EnableSimpleCardsTier=true

; Hover over a zoomed-out window to preview it without moving the camera
; Independent of overview card tiers; delay in milliseconds (300..3000)
;EnableCanvasPeek=true
;CanvasPeekDelayMs=1000

; Overview tier zoom thresholds
;OverviewCardEnterZoom=0.40
;OverviewCardExitZoom=0.45
;OverviewSimpleCardEnterZoom=0.10
;OverviewSimpleCardExitZoom=0.13

; Local speech-to-text transcription server URL for text card dictation
;DictationServerUrl=http://127.0.0.1:8765

; Unified passive skill library directory and external CLI auto-import
;SkillLibraryPath=
;AutoImportExternalSkills=true

; Automatically launch local transcription server if unreachable
;DictationAutoStart=true
;DictationLaunchCommand=
;DictationWorkingDirectory=
;DictationBootTimeoutSeconds=60

; Guidian account connection (OAuth + MCP); the read-only focused task card uses it
;GuidianIssuerBase=https://f00a27a6-8faf-404c-94ae-f73d6848afb1-00-1yxweanxn0wrc.spock.replit.dev
;GuidianShowFocusedTask=true
");
    }

    private static Dictionary<string, string> ParseIni(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawLine in File.ReadAllLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line[0] == ';' || line[0] == '#' || line[0] == '[')
                continue;

            int eq = line.IndexOf('=');
            if (eq <= 0) continue;

            string key = line[..eq].Trim();
            string val = line[(eq + 1)..].Trim();
            result[key] = val;
        }

        return result;
    }

    private static bool GetBool(Dictionary<string, string> values, string key, bool defaultValue)
    {
        if (!values.TryGetValue(key, out string? val))
            return defaultValue;
        return val.Equals("true", StringComparison.OrdinalIgnoreCase);
    }

    private static double GetDouble(Dictionary<string, string> values, string key, double defaultValue, double min, double max)
    {
        if (values.TryGetValue(key, out string? val)
            && double.TryParse(val, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsed)
            && double.IsFinite(parsed) && parsed >= min && parsed <= max)
        {
            return parsed;
        }
        return defaultValue;
    }

    private void WriteBool(string key, bool value)
        => WriteValues(new(StringComparer.OrdinalIgnoreCase) { [key] = value });

    private void WriteValues(Dictionary<string, bool> values)
    {
        var strings=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in values) strings[pair.Key]=pair.Value.ToString().ToLowerInvariant();
        WriteStrings(strings);
    }

    private void WriteStrings(Dictionary<string, string> values)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_configPath))!);
        if (!File.Exists(_configPath))
            WriteDefault();

        string[] lines = File.ReadAllLines(_configPath);
        var remaining = new HashSet<string>(values.Keys, StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].TrimStart();
            if (line.StartsWith(';') || line.StartsWith('#'))
                continue;

            int eq = line.IndexOf('=');
            if (eq <= 0)
                continue;

            string existingKey = line[..eq].Trim();
            if (!values.TryGetValue(existingKey, out string? value))
                continue;

            // Update duplicates too: the reader uses the last occurrence.
            lines[i] = $"{existingKey}={value}";
            remaining.Remove(existingKey);
        }

        if (remaining.Count > 0)
        {
            var updated = new List<string>(lines.Length + 2);
            updated.AddRange(lines);
            updated.Add("");
            foreach (string key in remaining)
                updated.Add($"{key}={values[key]}");
            lines = updated.ToArray();
        }

        File.WriteAllLines(_configPath, lines);
    }
}

internal sealed record CanvasPreferences(bool Search, bool AltPan, bool ZoomHotkey, bool MouseCurve,
    bool ScreenFixedWindows, bool ClipOffscreen, bool AutomaticMinimization, bool FlipRendering,
    bool StartupIntro = true, bool ReducedIntroMotion = false, bool LowQualityMode = false,
    bool LivePreviewsTier = true, bool DetailedCardsTier = true, bool SimpleCardsTier = true,
    double CardEnterZoom = OverviewZoomDefaults.CardEnter, double CardExitZoom = OverviewZoomDefaults.CardExit,
    double SimpleCardEnterZoom = OverviewZoomDefaults.SimpleCardEnter, double SimpleCardExitZoom = OverviewZoomDefaults.SimpleCardExit,
    bool ShowTaskbarInCanvas = true, bool AnimateWindowNavigation = true,
    bool DesktopPanMomentum = true, bool CanvasPanMomentum = true,
    bool ShortcutZoomOut = true, double ShortcutZoomOutAmount = OverviewZoomDefaults.ShortcutZoomOutAmount,
    bool EnableCanvasPeek = true, int CanvasPeekDelayMs = AppConfig.DefaultCanvasPeekDelayMs,
    bool SmoothZoom = true, double MaximumZoom = OverviewZoomDefaults.MaximumZoom,
    bool ZoomAcceleration = true,
    double FlightDurationSeconds = 3.0, double FlightCruisingScale = 1.0, string FlightProfile = "Helicopter",
    double FlightFullDurationDistance = WindowNavigationFlight.DefaultFullDurationDistance,
    double FlightFullClimbDistance = WindowNavigationFlight.DefaultFullClimbDistance,
    bool SimplifyWindowCardsDuringMotion = false, bool AsyncDesktopHandoff = false,
    bool ShortcutFlight = true, double ShortcutFlightDuration = OverviewZoomDefaults.DefaultShortcutFlightDuration,
    string DictationServerUrl = DictationDefaults.DefaultBaseUrl,
    bool DictationAutoStart = true,
    string DictationLaunchCommand = "",
    string DictationWorkingDirectory = "",
    int DictationBootTimeoutSeconds = DictationBootOptions.DefaultTimeoutSeconds);

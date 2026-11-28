using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class CanvasPreferencesTests : IDisposable
{
    [Fact]
    public void CanvasPeekDefaultsOnForLegacyConfigAndIsIndependentOfCardTiers()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "config.ini"), "EnableDetailedCardsTier=false\nEnableSimpleCardsTier=false\n");
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.True(config.EnableCanvasPeek);
        Assert.Equal(1000, config.CanvasPeekDelayMs);
        foreach (bool enabled in new[] { false, true })
        {
            var wanted = config.Preferences with { EnableCanvasPeek = enabled, CanvasPeekDelayMs = 1700 };
            config.SavePreferences(wanted);
            using var reopened = new AppConfig(directory: _directory); reopened.Load();
            Assert.Equal(wanted, reopened.Preferences);
            Assert.Equal(enabled, reopened.EnableCanvasPeek);
            Assert.Equal(1700, reopened.CanvasPeekDelayMs);
            Assert.False(reopened.EnableDetailedCardsTier);
            Assert.False(reopened.EnableSimpleCardsTier);
        }
    }

    [Theory]
    [InlineData("-1", 300)]
    [InlineData("299", 300)]
    [InlineData("300", 300)]
    [InlineData("1234", 1234)]
    [InlineData("3000", 3000)]
    [InlineData("3001", 3000)]
    [InlineData("2147483647", 3000)]
    [InlineData("NaN", 1000)]
    [InlineData("1.5", 1000)]
    [InlineData("invalid", 1000)]
    [InlineData("2147483648", 1000)]
    public void CanvasPeekDelayClampsIntegersAndFallsBackForInvalidInput(string delay, int expected)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "config.ini"), "CanvasPeekDelayMs=" + delay);
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.Equal(expected, config.CanvasPeekDelayMs);
        Assert.Equal(expected, config.Preferences.CanvasPeekDelayMs);
    }

    [Theory]
    [InlineData(0, 300)]
    [InlineData(4000, 3000)]
    public void SavingCanvasPeekClampsDelayWithoutLosingOtherPreferences(int delay, int expected)
    {
        using var config = new AppConfig(directory: _directory); config.Load();
        var wanted = config.Preferences with { EnableCanvasPeek = false, CanvasPeekDelayMs = delay, Search = false };
        config.SavePreferences(wanted);
        using var reopened = new AppConfig(directory: _directory); reopened.Load();
        Assert.Equal(wanted with { CanvasPeekDelayMs = expected }, reopened.Preferences);
    }

    [Fact]
    public void ShortcutZoomOutDefaultsOnAndDisabledAmountSurvivesReload()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "config.ini"), "DisableSearch=true\n");
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.True(config.EnableShortcutZoomOut);
        Assert.Equal(.15, config.ShortcutZoomOutAmount);
        foreach (bool enabled in new[] { false, true })
        {
            var wanted = config.Preferences with { ShortcutZoomOut = enabled, ShortcutZoomOutAmount = .37 };
            config.SavePreferences(wanted);
            using var reopened = new AppConfig(directory: _directory); reopened.Load();
            Assert.Equal(wanted, reopened.Preferences);
            Assert.Equal(enabled, reopened.EnableShortcutZoomOut);
            Assert.Equal(.37, reopened.ShortcutZoomOutAmount);
            Assert.False(reopened.DisableZoomHotkey);
        }
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-0.01")]
    [InlineData("0.81")]
    [InlineData("invalid")]
    public void InvalidShortcutZoomOutAmountFallsBackToDefault(string amount)
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "config.ini"), "ShortcutZoomOutAmount=" + amount);
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.Equal(.15, config.ShortcutZoomOutAmount);
    }

    [Fact]
    public void AppNavigationAnimationDefaultsOnAndCanBeDisabledWithoutChangingStartupMotion()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "config.ini"), "EnableStartupIntro=false\nReduceStartupMotion=true\n");
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.True(config.AnimateWindowNavigation);
        foreach (bool enabled in new[] { false, true })
        {
            config.SavePreferences(config.Preferences with { AnimateWindowNavigation = enabled });
            using var reopened = new AppConfig(directory: _directory); reopened.Load();
            Assert.Equal(enabled, reopened.AnimateWindowNavigation);
            Assert.False(reopened.EnableStartupIntro);
            Assert.True(reopened.ReduceStartupMotion);
        }
    }

    [Fact]
    public void LegacyConfigDefaultsBothPanMomentumOptionsOn()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "config.ini"), "LowQualityMode=true\n");
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.True(config.DesktopPanMomentum);
        Assert.True(config.CanvasPanMomentum);
        Assert.True(config.Preferences.DesktopPanMomentum);
        Assert.True(config.Preferences.CanvasPanMomentum);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void PanMomentumOptionsRoundTripIndependentlyOfQualityAndOtherMotion(bool desktop, bool canvas)
    {
        using var config = new AppConfig(directory: _directory); config.Load();
        var wanted = config.Preferences with { DesktopPanMomentum = desktop, CanvasPanMomentum = canvas,
            LowQualityMode = true, AnimateWindowNavigation = false, ReducedIntroMotion = true };
        config.SavePreferences(wanted);
        Assert.Equal(desktop, config.DesktopPanMomentum);
        Assert.Equal(canvas, config.CanvasPanMomentum);
        using var reopened = new AppConfig(directory: _directory); reopened.Load();
        Assert.Equal(wanted, reopened.Preferences);
    }

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "canvas-preferences-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void DefaultsKeepExperimentalResourceAndRenderingOptionsDisabled()
    {
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.Equal(new(true, true, true, true, true, false, false, false), config.Preferences);
        Assert.Contains(";EnableFlipRendering=false", File.ReadAllText(Path.Combine(_directory, "config.ini")));
        Assert.False(config.LowQualityMode);
        Assert.True(config.DesktopPanMomentum);
        Assert.True(config.CanvasPanMomentum);
        Assert.Contains(";DesktopPanMomentum=true", File.ReadAllText(Path.Combine(_directory, "config.ini")));
        Assert.Contains(";CanvasPanMomentum=true", File.ReadAllText(Path.Combine(_directory, "config.ini")));
        Assert.True(config.SmoothZoom);
        Assert.Contains(";SmoothZoom=true", File.ReadAllText(Path.Combine(_directory, "config.ini")));
        Assert.Equal(.40, config.OverviewCardEnterZoom);
        Assert.Equal(.45, config.OverviewCardExitZoom);
        Assert.Equal(.10, config.OverviewSimpleCardEnterZoom);
        Assert.Equal(.13, config.OverviewSimpleCardExitZoom);
        Assert.True(config.EnableCanvasPeek);
        Assert.Equal(1000, config.CanvasPeekDelayMs);
        Assert.Contains(";EnableCanvasPeek=true", File.ReadAllText(Path.Combine(_directory, "config.ini")));
        Assert.Contains(";CanvasPeekDelayMs=1000", File.ReadAllText(Path.Combine(_directory, "config.ini")));
    }

    [Fact]
    public void SaveRoundTripsAllSettingsAndPreservesCommentsUnknownKeysAndDuplicates()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "config.ini"),
            "; My comment\n[CanvasWindowComposer]\nFutureOption=keep\nDisableSearch=false\ndisablesearch=false\n");
        using var config = new AppConfig(directory: _directory); config.Load();
        var wanted = new CanvasPreferences(false, false, false, false, false, true, true, true, false, true, true);
        config.SavePreferences(wanted);
        Assert.Equal(wanted, config.Preferences);
        using var reopened = new AppConfig(directory: _directory); reopened.Load();
        Assert.Equal(wanted, reopened.Preferences);
        string contents = File.ReadAllText(Path.Combine(_directory, "config.ini"));
        Assert.Contains("; My comment", contents); Assert.Contains("FutureOption=keep", contents);
        Assert.Contains("DisableSearch=true", contents); Assert.Contains("disablesearch=true", contents);
    }

    [Fact]
    public void LegacyConfigEnablesIntroByDefaultAndMotionPreferencesRoundTrip()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "config.ini"), "DisableSearch=false\n");
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.True(config.EnableStartupIntro);
        Assert.False(config.ReduceStartupMotion);
        config.SavePreferences(config.Preferences with { StartupIntro = false, ReducedIntroMotion = true });
        using var reopened = new AppConfig(directory: _directory); reopened.Load();
        Assert.False(reopened.EnableStartupIntro);
        Assert.True(reopened.ReduceStartupMotion);
    }

    [Fact]
    public void EditingADetachedSnapshotDoesNotChangeRunningPolicy()
    {
        using var config = new AppConfig(directory: _directory); config.Load();
        var edits = config.Preferences with { AutomaticMinimization = true, FlipRendering = true };
        Assert.False(config.EnableAutomaticMinimization); Assert.False(config.EnableFlipRendering);
        config.SavePreferences(edits);
        Assert.True(config.EnableAutomaticMinimization); Assert.True(config.EnableFlipRendering);
    }

    [Fact]
    public void LowQualityIsOptInAndCanBeDisabledAgainWithoutChangingOtherSettings()
    {
        using var config = new AppConfig(directory: _directory); config.Load();
        var original = config.Preferences;
        config.SavePreferences(original with { LowQualityMode = true });
        Assert.True(config.LowQualityMode);
        using var reopened = new AppConfig(directory: _directory); reopened.Load();
        Assert.Equal(original with { LowQualityMode = true }, reopened.Preferences);
        config.SavePreferences(original);
        reopened.Load();
        Assert.False(reopened.LowQualityMode);
        Assert.Equal(original, reopened.Preferences);
    }

    [Fact]
    public void AsyncDesktopHandoffIsAnIndependentOptIn()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "config.ini"), "LowQualityMode=false\n");
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.False(config.EnableAsyncDesktopHandoff);
        config.SavePreferences(config.Preferences with { AsyncDesktopHandoff = true });
        using var reopened = new AppConfig(directory: _directory); reopened.Load();
        Assert.True(reopened.EnableAsyncDesktopHandoff);
        Assert.False(reopened.LowQualityMode);
        reopened.SavePreferences(reopened.Preferences with { AsyncDesktopHandoff = false });
        config.Load();
        Assert.False(config.EnableAsyncDesktopHandoff);
    }

    [Fact]
    public void MovingCardSimplificationIsAnIndependentOptIn()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "config.ini"), "LowQualityMode=true\n");
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.True(config.LowQualityMode);
        Assert.False(config.SimplifyWindowCardsDuringMotion);
        config.SavePreferences(config.Preferences with { LowQualityMode = false, SimplifyWindowCardsDuringMotion = true });
        using var reopened = new AppConfig(directory: _directory); reopened.Load();
        Assert.False(reopened.LowQualityMode);
        Assert.True(reopened.SimplifyWindowCardsDuringMotion);
    }

    [Fact]
    public void SmoothZoomOption_RoundTripsThroughPreferences()
    {
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.True(config.SmoothZoom);
        config.SavePreferences(config.Preferences with { SmoothZoom = false });
        using var reopened = new AppConfig(directory: _directory); reopened.Load();
        Assert.False(reopened.SmoothZoom);
    }

    [Fact]
    public void ZoomAcceleration_DefaultsToTrueAndRoundTripsThroughPreferences()
    {
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.True(config.ZoomAcceleration);
        Assert.True(config.Preferences.ZoomAcceleration);
        config.SavePreferences(config.Preferences with { ZoomAcceleration = false });
        using var reopened = new AppConfig(directory: _directory); reopened.Load();
        Assert.False(reopened.ZoomAcceleration);
        Assert.False(reopened.Preferences.ZoomAcceleration);
    }

    [Fact]
    public void ZoomAcceleration_CommentedInDefaultConfig()
    {
        using var config = new AppConfig(directory: _directory); config.Load();
        string text = File.ReadAllText(Path.Combine(_directory, "config.ini"));
        Assert.Contains(";ZoomAcceleration=true", text);
    }

    [Fact]
    public void FailedSaveKeepsTheRunningPreferences()
    {
        using var config = new AppConfig(directory: _directory); config.Load();
        var original = config.Preferences;
        using var locked = new FileStream(Path.Combine(_directory, "config.ini"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Throws<IOException>(() => config.SavePreferences(original with { AutomaticMinimization = true }));
        Assert.Equal(original, config.Preferences);
    }

    [Fact]
    public void SelectionRadiusRoundTripsWithoutChangingBooleanPreferences()
    {
        using var config=new AppConfig(directory:_directory);config.Load();var preferences=config.Preferences;
        config.SetSelectionRadius(2400);
        config.SavePreferences(preferences with { StartupIntro=false });
        using var reopened=new AppConfig(directory:_directory);reopened.Load();
        Assert.Equal(2400,reopened.SelectionRadius);Assert.Equal(preferences with { StartupIntro=false },reopened.Preferences);
        Assert.Throws<ArgumentOutOfRangeException>(()=>config.SetSelectionRadius(double.NaN));
        Assert.Equal(2400,config.SelectionRadius);
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("-50")]
    [InlineData("100001")]
    public void InvalidSelectionRadiusUsesTheDefault(string radius)
    {
        Directory.CreateDirectory(_directory);File.WriteAllText(Path.Combine(_directory,"config.ini"),"SelectionRadius="+radius);
        using var config=new AppConfig(directory:_directory);config.Load();Assert.Equal(1200,config.SelectionRadius);
    }

    [Fact]
    public void MaximumZoomRoundTripsAndClampsToRange()
    {
        Directory.CreateDirectory(_directory);
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.Equal(1.0, config.MaximumZoom);

        var wanted = config.Preferences with { MaximumZoom = 2.5 };
        config.SavePreferences(wanted);
        using var reopened = new AppConfig(directory: _directory); reopened.Load();
        Assert.Equal(2.5, reopened.MaximumZoom);
        Assert.Equal(2.5, reopened.Preferences.MaximumZoom);

        File.WriteAllText(Path.Combine(_directory, "config.ini"), "MaximumZoom=10.0\n");
        using var clampedHigh = new AppConfig(directory: _directory); clampedHigh.Load();
        Assert.Equal(OverviewZoomDefaults.MaximumZoom, clampedHigh.MaximumZoom);

        File.WriteAllText(Path.Combine(_directory, "config.ini"), "MaximumZoom=0.5\n");
        using var clampedLow = new AppConfig(directory: _directory); clampedLow.Load();
        Assert.Equal(OverviewZoomDefaults.MaximumZoom, clampedLow.MaximumZoom);
    }

    [Fact]
    public void DictationServerUrlDefaultsNormalizesAndRoundTrips()
    {
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.Equal(CanvasDesktop.Dictation.DictationDefaults.DefaultBaseUrl, config.DictationServerUrl);
        Assert.Contains(";DictationServerUrl=http://127.0.0.1:8765", File.ReadAllText(Path.Combine(_directory, "config.ini")));

        config.SavePreferences(config.Preferences with { DictationServerUrl = "http://localhost:9123/" });
        using var reopened = new AppConfig(directory: _directory); reopened.Load();
        Assert.Equal("http://localhost:9123", reopened.DictationServerUrl);
        Assert.Equal("http://localhost:9123", reopened.Preferences.DictationServerUrl);

        File.WriteAllText(Path.Combine(_directory, "config.ini"), "DictationServerUrl=not-a-valid-url\n");
        using var fallback = new AppConfig(directory: _directory); fallback.Load();
        Assert.Equal(CanvasDesktop.Dictation.DictationDefaults.DefaultBaseUrl, fallback.DictationServerUrl);
    }

    [Fact]
    public void DictationAutoBootPreferencesDefaultRoundTripAndClamp()
    {
        using var config = new AppConfig(directory: _directory); config.Load();
        Assert.False(config.DictationAutoStart);
        Assert.Equal(string.Empty, config.DictationLaunchCommand);
        Assert.Equal(string.Empty, config.DictationWorkingDirectory);
        Assert.Equal(60, config.DictationBootTimeoutSeconds);
        Assert.Contains(";DictationAutoStart=false", File.ReadAllText(Path.Combine(_directory, "config.ini")));

        var modified = config.Preferences with
        {
            DictationAutoStart = true,
            DictationLaunchCommand = "python server.py --port 8765",
            DictationWorkingDirectory = "C:\\VoiceServer",
            DictationBootTimeoutSeconds = 45
        };
        config.SavePreferences(modified);

        using var reopened = new AppConfig(directory: _directory); reopened.Load();
        Assert.True(reopened.DictationAutoStart);
        Assert.Equal("python server.py --port 8765", reopened.DictationLaunchCommand);
        Assert.Equal("C:\\VoiceServer", reopened.DictationWorkingDirectory);
        Assert.Equal(45, reopened.DictationBootTimeoutSeconds);
        Assert.Equal(modified, reopened.Preferences);

        File.WriteAllText(Path.Combine(_directory, "config.ini"), "DictationBootTimeoutSeconds=2\n");
        using var lowClamp = new AppConfig(directory: _directory); lowClamp.Load();
        Assert.Equal(5, lowClamp.DictationBootTimeoutSeconds);

        File.WriteAllText(Path.Combine(_directory, "config.ini"), "DictationBootTimeoutSeconds=9999\n");
        using var highClamp = new AppConfig(directory: _directory); highClamp.Load();
        Assert.Equal(600, highClamp.DictationBootTimeoutSeconds);

        File.WriteAllText(Path.Combine(_directory, "config.ini"), "DictationBootTimeoutSeconds=invalid\n");
        using var invalidFallback = new AppConfig(directory: _directory); invalidFallback.Load();
        Assert.Equal(60, invalidFallback.DictationBootTimeoutSeconds);
    }

    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}

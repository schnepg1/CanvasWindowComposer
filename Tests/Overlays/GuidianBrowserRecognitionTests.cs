using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using CanvasDesktop.Ai.Guidian;
using CanvasDesktop.Overlays;
using CanvasDesktop.Platform;
using Xunit;

namespace CanvasDesktop.Tests;

public class GuidianBrowserRecognitionTests
{
    private const string Issuer = "https://guidian.test";
    private static readonly Guid Desktop = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly IntPtr Handle = new(10);

    [Theory]
    [InlineData("https://guidian.test/roadmap", true)]
    [InlineData("https://GUIDIAN.test:443/path?q=1", true)]
    [InlineData("guidian.test/roadmap", true)]
    [InlineData("guidian.test", true)]
    [InlineData("GUIDIAN.test:443/roadmap", true)]
    [InlineData("guidian.test:444/", false)]
    [InlineData("http://guidian.test/", false)]
    [InlineData("https://guidian.test:444/", false)]
    [InlineData("https://guidian.test.evil/", false)]
    [InlineData("guidian.test.evil/roadmap", false)]
    [InlineData("https://guidian.test@evil.test/", false)]
    [InlineData("guidian.test@evil.test/", false)]
    [InlineData("https://user@guidian.test/", false)]
    [InlineData("user@guidian.test/", false)]
    [InlineData("https://guidian.test roadmap", false)]
    [InlineData("guidian.test roadmap", false)]
    [InlineData("search for guidian.test", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void MatchesExactConfiguredHostAndPort(string? address, bool expected)
        => Assert.Equal(expected, GuidianOrigin.Matches(address, Issuer));

    [Fact]
    public void SchemeLessDisplayIsMatchedButNotTreatedAsVerifiedHttps()
    {
        GuidianOriginMatch match = GuidianOrigin.TryMatch("guidian.test/roadmap", Issuer);
        Assert.True(match.Matched);
        Assert.False(match.HttpsVerified);

        GuidianOriginMatch https = GuidianOrigin.TryMatch("https://guidian.test/roadmap", Issuer);
        Assert.True(https.Matched);
        Assert.True(https.HttpsVerified);
    }

    [Fact]
    public void MatchesOnlyHttpsIssuer()
    {
        Assert.False(GuidianOrigin.Matches("https://guidian.test/", "http://guidian.test"));
        Assert.False(GuidianOrigin.Matches("https://guidian.test/", "not a url"));
    }

    [Fact]
    public async Task FindsTrackedBrowserShowingConfiguredOrigin()
    {
        var reader = new FakeReader { Sample = new("https://guidian.test/roadmap", false) };
        var discovery = Discovery(reader, _ => "chrome.exe");

        GuidianBrowserScanResult result = await discovery.ScanAsync(
            [new GuidianBrowserCandidate(Handle, 100)], Desktop, Issuer, CancellationToken.None);

        GuidianBrowserMatch match = Assert.IsType<GuidianBrowserMatch>(result.Match);
        Assert.Equal(Handle, match.Handle);
        Assert.Equal(100u, match.ProcessId);
        Assert.Equal("chrome.exe", match.ExecutableName);
        Assert.Equal(Desktop, match.DesktopId);
        Assert.True(match.HttpsVerified);
        Assert.False(result.Retryable);
        Assert.Equal(1, reader.Reads);
    }

    [Fact]
    public async Task MatchesSchemeLessDisplayedHostAsUnverified()
    {
        var reader = new FakeReader { Sample = new("guidian.test/roadmap", false) };
        var discovery = Discovery(reader, _ => "chrome.exe");

        GuidianBrowserScanResult result = await discovery.ScanAsync(
            [new GuidianBrowserCandidate(Handle, 100)], Desktop, Issuer, CancellationToken.None);

        GuidianBrowserMatch match = Assert.IsType<GuidianBrowserMatch>(result.Match);
        Assert.False(match.HttpsVerified);
    }

    [Fact]
    public async Task FindsBrowserAfterManyNonBrowserWindows()
    {
        const uint browserPid = 500;
        var reader = new FakeReader { Sample = new("guidian.test/roadmap", false) };
        var discovery = Discovery(reader, pid => pid == browserPid ? "chrome.exe" : "notepad.exe");
        var candidates = new List<GuidianBrowserCandidate>();
        for (int i = 0; i < 30; i++)
            candidates.Add(new GuidianBrowserCandidate(new IntPtr(100 + i), (uint)(100 + i)));
        candidates.Add(new GuidianBrowserCandidate(new IntPtr(900), browserPid));

        GuidianBrowserScanResult result = await discovery.ScanAsync(
            candidates, Desktop, Issuer, CancellationToken.None);

        GuidianBrowserMatch match = Assert.IsType<GuidianBrowserMatch>(result.Match);
        Assert.Equal(browserPid, match.ProcessId);
        Assert.Equal(1, reader.Reads);
    }

    [Fact]
    public async Task IgnoresEditableUncommittedOmniboxValue()
    {
        var reader = new FakeReader { Sample = new("https://guidian.test/roadmap", IsEditing: true) };
        var discovery = Discovery(reader, _ => "chrome.exe");
        var match = new GuidianBrowserMatch(Handle, 100, "chrome.exe", Desktop);

        GuidianBrowserScanResult scan = await discovery.ScanAsync(
            [new GuidianBrowserCandidate(Handle, 100)], Desktop, Issuer, CancellationToken.None);
        Assert.Null(scan.Match);
        Assert.True(scan.Retryable);
        Assert.Equal(GuidianBrowserConfirmResult.Retryable,
            await discovery.ConfirmAsync(match, Issuer, CancellationToken.None));
    }

    [Fact]
    public async Task IgnoresUnsupportedBrowserWithoutReadingItsAddress()
    {
        var reader = new FakeReader
        {
            Sample = new("https://guidian.test/roadmap", false),
            Supported = exe => exe != "firefox.exe"
        };
        var discovery = Discovery(reader, _ => "firefox.exe");

        GuidianBrowserScanResult result = await discovery.ScanAsync(
            [new GuidianBrowserCandidate(Handle, 100)], Desktop, Issuer, CancellationToken.None);
        Assert.Null(result.Match);
        Assert.False(result.Retryable);
        Assert.Equal(0, reader.Reads);
    }

    [Fact]
    public async Task IgnoresAddressThatIsNotTheConfiguredOrigin()
    {
        var reader = new FakeReader { Sample = new("https://example.test/roadmap", false) };
        var discovery = Discovery(reader, _ => "msedge.exe");

        GuidianBrowserScanResult result = await discovery.ScanAsync(
            [new GuidianBrowserCandidate(Handle, 100)], Desktop, Issuer, CancellationToken.None);
        Assert.Null(result.Match);
        Assert.False(result.Retryable);
    }

    [Fact]
    public async Task StopsAfterBoundedCandidateCount()
    {
        var reader = new FakeReader { Sample = new("https://example.test/", false) };
        var discovery = Discovery(reader, _ => "chrome.exe");
        var candidates = new List<GuidianBrowserCandidate>();
        for (int i = 0; i < GuidianBrowserDiscovery.MaxCandidates + 4; i++)
            candidates.Add(new GuidianBrowserCandidate(new IntPtr(100 + i), (uint)(100 + i)));

        GuidianBrowserScanResult result = await discovery.ScanAsync(
            candidates, Desktop, Issuer, CancellationToken.None);
        Assert.Null(result.Match);
        Assert.Equal(GuidianBrowserDiscovery.MaxCandidates, reader.Reads);
    }

    [Fact]
    public async Task RevalidatesProcessIdentityBeforeReading()
    {
        var reader = new FakeReader { Sample = new("https://guidian.test/roadmap", false) };
        var discovery = Discovery(reader, _ => "chrome.exe", _ => 999u);
        var match = new GuidianBrowserMatch(Handle, 100, "chrome.exe", Desktop);

        GuidianBrowserScanResult result = await discovery.ScanAsync(
            [new GuidianBrowserCandidate(Handle, 100)], Desktop, Issuer, CancellationToken.None);
        Assert.Null(result.Match);
        Assert.Equal(0, reader.Reads);
        Assert.Equal(GuidianBrowserConfirmResult.NotMatched,
            await discovery.ConfirmAsync(match, Issuer, CancellationToken.None));
    }

    [Fact]
    public async Task CancellingScanDoesNotInspectAnotherBrowser()
    {
        var reader = new HangingReader();
        var discovery = Discovery(reader, _ => "chrome.exe",
            perWindowTimeout: TimeSpan.FromSeconds(2), overallTimeout: TimeSpan.FromSeconds(3));
        using var cancel = new CancellationTokenSource();
        try
        {
            var scan = discovery.ScanAsync(
                [new GuidianBrowserCandidate(Handle, 100), new GuidianBrowserCandidate(new IntPtr(200), 200)],
                Desktop, Issuer, cancel.Token);
            Assert.True(reader.Started.Wait(TimeSpan.FromSeconds(2)));
            cancel.Cancel();
            await scan.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(1, reader.Invocations);
        }
        finally { reader.Release.Set(); }
    }

    [Fact]
    public void ConfirmationIsRejectedAfterCameraOrNavigationChanges()
    {
        var camera = new CanvasCamera(10, 20, 1);
        Assert.True(OverviewManager.IsGuidianConfirmationCurrent(4, 4, camera, camera, false, false));
        Assert.False(OverviewManager.IsGuidianConfirmationCurrent(4, 5, camera, camera, false, false));
        Assert.False(OverviewManager.IsGuidianConfirmationCurrent(4, 4, camera, camera with { X = 30 }, false, false));
        Assert.False(OverviewManager.IsGuidianConfirmationCurrent(4, 4, camera, camera, true, false));
        Assert.False(OverviewManager.IsGuidianConfirmationCurrent(4, 4, camera, camera, false, true));
    }

    [Fact]
    public async Task HangingProviderKeepsGateClosedSoScansDoNotAccumulateThreads()
    {
        var reader = new HangingReader();
        var discovery = Discovery(reader, _ => "chrome.exe",
            perWindowTimeout: TimeSpan.FromMilliseconds(50), overallTimeout: TimeSpan.FromMilliseconds(400));
        var candidate = new GuidianBrowserCandidate(Handle, 100);
        try
        {
            Task<GuidianBrowserScanResult> first = discovery.ScanAsync(
                [candidate], Desktop, Issuer, CancellationToken.None);
            Assert.True(reader.Started.Wait(TimeSpan.FromSeconds(2)), "The provider was never invoked.");
            GuidianBrowserScanResult firstResult = await first.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Null(firstResult.Match);
            Assert.True(firstResult.Retryable);

            // The provider is still blocked. The gate must keep the next scan from
            // starting another UI Automation call or blocking on the stuck one.
            var clock = Stopwatch.StartNew();
            Task<GuidianBrowserScanResult> second = discovery.ScanAsync(
                [candidate], Desktop, Issuer, CancellationToken.None);
            GuidianBrowserScanResult secondResult = await second.WaitAsync(TimeSpan.FromSeconds(2));
            clock.Stop();
            Assert.Null(secondResult.Match);
            Assert.True(secondResult.Retryable);
            Assert.Equal(1, reader.Invocations);
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(1));
        }
        finally
        {
            reader.Release.Set();
        }
    }

    [Fact]
    public async Task ConfirmReportsRetryableWhileAnotherReadIsStuck()
    {
        var reader = new HangingReader();
        var discovery = Discovery(reader, _ => "chrome.exe",
            perWindowTimeout: TimeSpan.FromMilliseconds(50), overallTimeout: TimeSpan.FromMilliseconds(400));
        var candidate = new GuidianBrowserCandidate(Handle, 100);
        var match = new GuidianBrowserMatch(Handle, 100, "chrome.exe", Desktop);
        try
        {
            Task<GuidianBrowserScanResult> scan = discovery.ScanAsync(
                [candidate], Desktop, Issuer, CancellationToken.None);
            Assert.True(reader.Started.Wait(TimeSpan.FromSeconds(2)));
            Assert.True((await scan.WaitAsync(TimeSpan.FromSeconds(3))).Retryable);

            // The busy gate must surface as Retryable, never as a definitive
            // nonmatch that would make the caller open a duplicate browser.
            GuidianBrowserConfirmResult confirm = await discovery
                .ConfirmAsync(match, Issuer, CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(GuidianBrowserConfirmResult.Retryable, confirm);
            Assert.Equal(1, reader.Invocations);
        }
        finally
        {
            reader.Release.Set();
        }
    }

    [Fact]
    public async Task ConfirmRejectsNavigationThatMovedAway()
    {
        var reader = new FakeReader { Sample = new("https://example.test/", false) };
        var discovery = Discovery(reader, _ => "chrome.exe");
        var match = new GuidianBrowserMatch(Handle, 100, "chrome.exe", Desktop);

        Assert.Equal(GuidianBrowserConfirmResult.NotMatched,
            await discovery.ConfirmAsync(match, Issuer, CancellationToken.None));
    }

    [Fact]
    public async Task ConfirmAcceptsNavigationStillShowingOrigin()
    {
        var reader = new FakeReader { Sample = new("https://guidian.test/roadmap", false) };
        var discovery = Discovery(reader, _ => "chrome.exe");
        var match = new GuidianBrowserMatch(Handle, 100, "chrome.exe", Desktop);

        Assert.Equal(GuidianBrowserConfirmResult.Confirmed,
            await discovery.ConfirmAsync(match, Issuer, CancellationToken.None));
    }

    [Fact]
    public async Task ConfirmRejectsReusedProcessBeforeReading()
    {
        var reader = new FakeReader { Sample = new("https://guidian.test/roadmap", false) };
        var discovery = Discovery(reader, _ => "chrome.exe", _ => 999u);
        var match = new GuidianBrowserMatch(Handle, 100, "chrome.exe", Desktop);

        Assert.Equal(GuidianBrowserConfirmResult.NotMatched,
            await discovery.ConfirmAsync(match, Issuer, CancellationToken.None));
        Assert.Equal(0, reader.Reads);
    }

    [Theory]
    [InlineData(true, GuidianConnectionState.Ready, 2, true, true)]
    [InlineData(true, GuidianConnectionState.Connecting, 2, true, true)]
    [InlineData(true, GuidianConnectionState.Disconnected, 2, true, false)]
    [InlineData(false, GuidianConnectionState.Ready, 2, true, false)]
    [InlineData(true, GuidianConnectionState.Ready, 0, true, false)]
    [InlineData(true, GuidianConnectionState.Ready, 1, true, false)]
    [InlineData(true, GuidianConnectionState.Ready, 2, false, false)]
    public void ScansOnlyWhenGuidianCardIsEnabledConnectedAndVisible(bool enabled,
        GuidianConnectionState connection, int mode, bool visible, bool expected)
        => Assert.Equal(expected, OverviewManager.ShouldScanGuidianBrowser(
            enabled, connection, (OverviewMode)mode, visible));

    [Theory]
    [InlineData(true, true, true, "Return")]
    [InlineData(false, true, true, "FocusBrowser")]
    [InlineData(false, false, true, "FocusPlace")]
    [InlineData(false, false, false, "OpenBrowser")]
    public void NavigationPriorityPrefersReturnThenBrowserThenPlace(bool canReturn, bool hasBrowser,
        bool hasPlace, string expected)
        => Assert.Equal(expected, GuidianNavigation.Decide(canReturn, hasBrowser, hasPlace).ToString());

    private static GuidianBrowserDiscovery Discovery(IBrowserAddressBarReader reader,
        Func<uint, string> executable, Func<IntPtr, uint>? processId = null,
        TimeSpan? perWindowTimeout = null, TimeSpan? overallTimeout = null)
        => new(reader, executable, processId, perWindowTimeout, overallTimeout);

    private sealed class FakeReader : IBrowserAddressBarReader
    {
        public BrowserAddressSample Sample { get; init; }
        public Func<string, bool> Supported { get; init; } = _ => true;
        public int Reads { get; private set; }

        public bool Supports(string executableName) => Supported(executableName);

        public BrowserAddressSample ReadActiveAddress(IntPtr handle, string executableName)
        {
            Reads++;
            return Sample;
        }
    }

    private sealed class HangingReader : IBrowserAddressBarReader
    {
        private int _invocations;
        public int Invocations => Volatile.Read(ref _invocations);
        public ManualResetEventSlim Started { get; } = new(false);
        public ManualResetEventSlim Release { get; } = new(false);

        public bool Supports(string executableName) => true;

        public BrowserAddressSample ReadActiveAddress(IntPtr handle, string executableName)
        {
            Interlocked.Increment(ref _invocations);
            Started.Set();
            Release.Wait(TimeSpan.FromSeconds(5));
            return default;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CanvasDesktop.Platform;
using CanvasDesktop.Workspace;

namespace CanvasDesktop.Overlays;

/// <summary>A tracked window that may host the Guidian origin; the executable is resolved off-thread.</summary>
internal readonly record struct GuidianBrowserCandidate(IntPtr Handle, uint ProcessId);

/// <summary>
/// An open browser window confirmed to show the configured Guidian origin. The
/// address itself is never stored or logged, only the identity needed to
/// revalidate the window before navigating to it.
/// </summary>
internal sealed record GuidianBrowserMatch(IntPtr Handle, uint ProcessId, string ExecutableName,
    Guid DesktopId, bool HttpsVerified = false);

/// <summary>Result of comparing a displayed address with the configured issuer.</summary>
internal readonly record struct GuidianOriginMatch(bool Matched, bool HttpsVerified);

/// <summary>
/// Scan result. <see cref="Retryable"/> means at least one candidate could not be
/// read definitively (reader busy, timed out, editing, or unreadable), so a
/// missing match is not proof that the previous match moved away.
/// </summary>
internal readonly record struct GuidianBrowserScanResult(GuidianBrowserMatch? Match, bool Retryable);

/// <summary>Outcome of re-reading a cached match before navigating.</summary>
internal enum GuidianBrowserConfirmResult { Confirmed, NotMatched, Retryable }

/// <summary>Outcome of one bounded address-bar read.</summary>
internal enum BrowserReadStatus { Read, Busy, TimedOut, Cancelled }

internal readonly record struct BrowserReadResult(BrowserReadStatus Status, BrowserAddressSample Sample);

/// <summary>Exact origin comparison shared by discovery and saved-place eligibility.</summary>
internal static class GuidianOrigin
{
    internal static bool Matches(string? address, string issuer) => TryMatch(address, issuer).Matched;

    /// <summary>
    /// Matches the configured host/port. An explicit https scheme is verified; a
    /// scheme-less omnibox value (Chromium hides https for secure pages) can only
    /// prove the host, so it is reported as unverified. Matching never transmits
    /// data: navigation only pans the canvas to the already-open window.
    /// </summary>
    internal static GuidianOriginMatch TryMatch(string? address, string issuer)
    {
        if (!Uri.TryCreate(issuer, UriKind.Absolute, out Uri? origin) || origin == null) return default;
        if (origin.Scheme != Uri.UriSchemeHttps) return default;
        if (!TryParseDisplayed(address, out Uri url, out bool hasScheme)) return default;
        if (origin.UserInfo.Length != 0 || url.UserInfo.Length != 0) return default;
        if (!string.Equals(origin.IdnHost, url.IdnHost, StringComparison.OrdinalIgnoreCase)) return default;
        if (origin.Port != url.Port) return default;
        // Only an explicit https scheme proves https; an explicit http does not match.
        if (hasScheme && url.Scheme != Uri.UriSchemeHttps) return default;
        return new GuidianOriginMatch(true, hasScheme);
    }

    private static bool TryParseDisplayed(string? address, out Uri uri, out bool hasScheme)
    {
        uri = null!;
        hasScheme = false;
        if (address is not { Length: > 0 and <= 2048 }) return false;
        string text = address.Trim();
        if (text.Length == 0 || text.Any(char.IsControl) || text.Any(char.IsWhiteSpace)) return false;
        // Backslashes are normalized by Uri into slashes; reject them outright so a
        // pasted path cannot masquerade as the configured host.
        if (text.Contains('\\')) return false;
        if (text.Contains("://", StringComparison.Ordinal))
        {
            hasScheme = true;
            if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? parsed)) return false;
            if (parsed.Scheme != Uri.UriSchemeHttps && parsed.Scheme != Uri.UriSchemeHttp) return false;
            uri = parsed;
            return true;
        }
        // Fail closed: no scheme-relative display is accepted, and the scheme-less
        // text is only parsed to obtain the exact host/port shown in the omnibox.
        if (text.StartsWith("//", StringComparison.Ordinal)) return false;
        if (!Uri.TryCreate("https://" + text, UriKind.Absolute, out Uri? schemeLess)) return false;
        if (schemeLess.IdnHost.Length == 0) return false;
        uri = schemeLess;
        return true;
    }
}

/// <summary>
/// Bounded, coalesced off-thread discovery of an open browser window showing the
/// configured Guidian origin. Each candidate read is time-boxed and the whole
/// scan stops after a fixed budget so a stalled browser cannot pin a worker.
/// At most one UI Automation read is outstanding at a time: a read that ignores
/// its timeout keeps the gate closed, so repeated scans fail closed instead of
/// accumulating stuck provider threads.
/// </summary>
internal sealed class GuidianBrowserDiscovery
{
    internal const int MaxCandidates = 12;
    internal const int MaxTrackedCandidates = 64;
    // Measured cold FromHandle+FindAll on this machine: Chrome ~120 ms, Edge ~20 ms.
    // The per-window budget includes ancestry and value reads, so keep a wide
    // margin for cold/slow machines while the single-flight gate bounds a stuck
    // provider to one outstanding call.
    internal static readonly TimeSpan PerWindowTimeout = TimeSpan.FromMilliseconds(750);
    internal static readonly TimeSpan OverallTimeout = TimeSpan.FromMilliseconds(3000);

    private readonly IBrowserAddressBarReader _reader;
    private readonly Func<uint, string> _executableName;
    private readonly Func<IntPtr, uint>? _windowProcessId;
    private readonly TimeSpan _perWindowTimeout;
    private readonly TimeSpan _overallTimeout;

    // 0 = idle, 1 = a UI Automation read is still outstanding. The read clears it
    // only when the provider actually returns, not when the scan stops waiting.
    private int _readInFlight;

    public GuidianBrowserDiscovery(IBrowserAddressBarReader reader, Func<uint, string> executableName,
        Func<IntPtr, uint>? windowProcessId = null,
        TimeSpan? perWindowTimeout = null, TimeSpan? overallTimeout = null)
    {
        _reader = reader;
        _executableName = executableName;
        _windowProcessId = windowProcessId;
        _perWindowTimeout = perWindowTimeout ?? PerWindowTimeout;
        _overallTimeout = overallTimeout ?? OverallTimeout;
    }

    internal Task<GuidianBrowserScanResult> ScanAsync(IReadOnlyList<GuidianBrowserCandidate> candidates,
        Guid desktop, string issuer, CancellationToken cancellation)
        => Task.Run(() => ScanCoreAsync(candidates, desktop, issuer, cancellation), cancellation);

    private async Task<GuidianBrowserScanResult> ScanCoreAsync(IReadOnlyList<GuidianBrowserCandidate> candidates,
        Guid desktop, string issuer, CancellationToken cancellation)
    {
        // Non-browser windows are skipped before the browser-read budget is spent,
        // so a dozen unrelated windows cannot hide a tracked browser further down.
        int count = Math.Min(candidates.Count, MaxTrackedCandidates);
        if (count == 0) return new(null, Retryable: false);
        using var overall = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        overall.CancelAfter(_overallTimeout);
        int reads = 0;
        bool retryable = false;
        for (int i = 0; i < count; i++)
        {
            if (overall.IsCancellationRequested || reads >= MaxCandidates) break;
            GuidianBrowserCandidate candidate = candidates[i];
            // Only verified supported browser process identities reach UI Automation.
            if (!IsCurrentProcess(candidate)) continue;
            string executable;
            try { executable = _executableName(candidate.ProcessId); }
            catch (Exception) { continue; }
            // Verified supported browser process identity before any UI Automation.
            if (!BrowserSupport.Supports(executable) || !_reader.Supports(executable)) continue;
            reads++;
            BrowserReadResult read = await ReadBoundedAsync(candidate.Handle, executable, overall.Token)
                .ConfigureAwait(false);
            if (read.Status != BrowserReadStatus.Read)
            {
                // The gate is still closed or the read was cancelled; stop instead
                // of spinning and report that a later scan should try again.
                retryable = true;
                break;
            }
            BrowserAddressSample sample = read.Sample;
            if (!sample.HasCommittedAddress)
            {
                // Editing or unreadable is not proof the page moved away.
                retryable = true;
                continue;
            }
            GuidianOriginMatch origin = GuidianOrigin.TryMatch(sample.Address, issuer);
            if (origin.Matched)
                return new(new GuidianBrowserMatch(candidate.Handle, candidate.ProcessId, executable,
                    desktop, origin.HttpsVerified), Retryable: false);
        }
        return new(null, retryable);
    }

    /// <summary>Re-reads the active address bar before acting on a cached match.</summary>
    internal Task<GuidianBrowserConfirmResult> ConfirmAsync(GuidianBrowserMatch match, string issuer,
        CancellationToken cancellation)
        => Task.Run(() => ConfirmCoreAsync(match, issuer, cancellation), cancellation);

    private async Task<GuidianBrowserConfirmResult> ConfirmCoreAsync(GuidianBrowserMatch match, string issuer,
        CancellationToken cancellation)
    {
        if (!BrowserSupport.Supports(match.ExecutableName) || !_reader.Supports(match.ExecutableName))
            return GuidianBrowserConfirmResult.NotMatched;
        if (_windowProcessId != null && _windowProcessId(match.Handle) != match.ProcessId)
            return GuidianBrowserConfirmResult.NotMatched;
        BrowserReadResult read = await ReadBoundedAsync(match.Handle, match.ExecutableName, cancellation)
            .ConfigureAwait(false);
        if (read.Status != BrowserReadStatus.Read) return GuidianBrowserConfirmResult.Retryable;
        if (!read.Sample.HasCommittedAddress) return GuidianBrowserConfirmResult.Retryable;
        return GuidianOrigin.TryMatch(read.Sample.Address, issuer).Matched
            ? GuidianBrowserConfirmResult.Confirmed
            : GuidianBrowserConfirmResult.NotMatched;
    }

    private bool IsCurrentProcess(GuidianBrowserCandidate candidate)
        => _windowProcessId == null || _windowProcessId(candidate.Handle) == candidate.ProcessId;

    private async Task<BrowserReadResult> ReadBoundedAsync(IntPtr handle, string executable,
        CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested)
            return new(BrowserReadStatus.Cancelled, default);
        // Fail closed while a previous provider call is still stuck: one bad
        // browser must not spawn an unbounded number of blocked worker threads.
        if (Interlocked.CompareExchange(ref _readInFlight, 1, 0) != 0)
            return new(BrowserReadStatus.Busy, default);
        Task<BrowserAddressSample> read = Task.Run(() =>
        {
            // The card may have been hidden after the worker was queued.
            try { return cancellation.IsCancellationRequested ? default : SafeRead(handle, executable); }
            finally { Interlocked.Exchange(ref _readInFlight, 0); }
        });
        Task finished = await Task.WhenAny(read, Task.Delay(_perWindowTimeout, cancellation)).ConfigureAwait(false);
        if (finished != read)
        {
            // Timed out (or cancelled); the read keeps the gate until it truly returns.
            return new(cancellation.IsCancellationRequested
                ? BrowserReadStatus.Cancelled
                : BrowserReadStatus.TimedOut, default);
        }
        try { return new(BrowserReadStatus.Read, await read.ConfigureAwait(false)); }
        catch (Exception) { return new(BrowserReadStatus.Busy, default); }
    }

    private BrowserAddressSample SafeRead(IntPtr handle, string executable)
    {
        try { return _reader.ReadActiveAddress(handle, executable); }
        catch (Exception) { return default; }
    }
}

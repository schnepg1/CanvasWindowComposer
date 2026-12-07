using System;
using System.IO;
using CanvasDesktop.Ai.Guidian;
using CanvasDesktop.Hosting;

namespace CanvasDesktop.Agent;

/// <summary>One Guidian session per configured issuer, recreated when the issuer changes.</summary>
internal static class GuidianServices
{
    private static readonly object Gate = new();
    private static GuidianSession? _session;
    private static string? _issuer;

    internal static string CredentialPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CanvasWindowComposer", "AI", "guidian.dat");

    internal static GuidianSession Get(IAppConfig config)
    {
        string issuer = GuidianOptions.Normalize(config.GuidianIssuerBase);
        lock (Gate)
        {
            if (_session != null && string.Equals(_issuer, issuer, StringComparison.Ordinal)) return _session;
            _session?.Dispose();
            _session = new GuidianSession(AiServices.Http, new WindowsGuidianCredentialStore(CredentialPath),
                AiServices.OpenBrowser, new GuidianOptions(issuer));
            _issuer = issuer;
            return _session;
        }
    }
}

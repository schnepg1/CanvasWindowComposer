using System;
using System.Threading.Tasks;
using System.Windows;

namespace CanvasDesktop.Overlays;

/// <summary>
/// The small surface a console host needs from either presentation of a live agent
/// session: the WebView2 terminal or the Fluent chat transcript.
/// </summary>
internal interface IAgentConsolePane : IDisposable
{
    FrameworkElement Visual { get; }
    event Action<string>? StatusChanged;
    double FontSize { get; set; }
    Task Attach(bool observe);
    void Disconnect();
    void Clear();
    void SetHostResizing(bool resizing);
}

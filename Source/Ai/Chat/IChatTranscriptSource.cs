using System;
using System.Threading;
using System.Threading.Tasks;
using CanvasDesktop.Ai;

namespace CanvasDesktop.Agent;

/// <summary>
/// Feeds a <see cref="ChatTranscriptEngine"/> from a live agent session and keeps
/// the app's existing prompt path as the only way output is sent.
/// </summary>
internal interface IChatTranscriptSource : IDisposable
{
    ChatTranscriptEngine Engine { get; }
    event Action? Changed;
    event Action<string>? StatusChanged;
    bool IsAttached { get; }
    bool IsObserving { get; }
    Task Attach(bool observe, CancellationToken cancellation = default);
    Task SendAsync(string text, CancellationToken cancellation = default);
    Task CancelAsync(CancellationToken cancellation = default);
    void Clear();
    void Disconnect();
}

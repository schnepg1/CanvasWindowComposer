using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CanvasDesktop.Ai.Guidian;

namespace CanvasDesktop.Agent;

/// <summary>
/// Guidian connection controls. Sign-in happens in the system browser; this panel only reports the
/// state the session publishes and never touches the token.
/// </summary>
internal sealed class GuidianConnectionPanel : UserControl, IDisposable
{
    private static SolidColorBrush Brush(string hex) => (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;

    private readonly Func<GuidianSession> _session;
    private readonly TextBlock _account = new()
    {
        TextWrapping = TextWrapping.Wrap, Foreground = Brush("#F1F5F9"), FontSize = 13, Margin = new Thickness(0, 0, 0, 6)
    };
    private readonly TextBlock _status = new()
    {
        TextWrapping = TextWrapping.Wrap, Foreground = Brush("#94A3B8"), FontSize = 12, Margin = new Thickness(0, 0, 0, 8)
    };
    private readonly FluentButton _connect = new() { Content = "Connect Guidian", Margin = new Thickness(0, 0, 8, 0) };
    private readonly FluentButton _disconnect = new() { Content = "Disconnect", Margin = new Thickness(0, 0, 8, 0) };
    private readonly FluentButton _refresh = new() { Content = "Refresh now" };

    // A browser sign-in is user-paced: creating a Guidian account or verifying an address easily
    // outlasts an ordinary request, and when this allowance runs out the loopback listener is closed
    // and the browser's callback fails with a refused connection.
    private static readonly TimeSpan SignInAllowance = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan OperationAllowance = TimeSpan.FromMinutes(5);

    private GuidianSession? _attached;
    private CancellationTokenSource? _operation;
    private bool _disposed;

    public GuidianConnectionPanel(Func<GuidianSession> session)
    {
        _session = session;
        var root = new StackPanel { Orientation = Orientation.Vertical };
        root.Children.Add(_account);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        actions.Children.Add(_connect);
        actions.Children.Add(_disconnect);
        actions.Children.Add(_refresh);
        root.Children.Add(actions);
        root.Children.Add(_status);
        Content = root;

        _connect.Click += async (_, _) => await RunAsync((session, token) => session.ConnectAsync(token), SignInAllowance);
        _refresh.Click += async (_, _) => await RunAsync((session, token) => session.RefreshAsync(token));
        _disconnect.Click += async (_, _) => await RunAsync((session, token) => session.DisconnectAsync(token));

        Attach();
    }

    /// <summary>Binds to the active session, following an issuer change that replaced it.</summary>
    private void Attach()
    {
        GuidianSession session = _session();
        if (!ReferenceEquals(_attached, session))
        {
            if (_attached != null) _attached.StateChanged -= OnStateChanged;
            _attached = session;
            _attached.StateChanged += OnStateChanged;
        }
        Render(session.Snapshot);
    }

    private void OnStateChanged(GuidianSnapshot snapshot)
    {
        if (_disposed) return;
        if (Dispatcher.CheckAccess()) Render(snapshot);
        else Dispatcher.BeginInvoke((Action)(() => Render(snapshot)));
    }

    private void Render(GuidianSnapshot snapshot)
    {
        _account.Text = snapshot.Account is { } account ? account.Email ?? account.UserId : "No Guidian account connected";
        _status.Text = snapshot.State switch
        {
            GuidianConnectionState.Disconnected => snapshot.Message ?? "Connect to show your focused task in the canvas.",
            GuidianConnectionState.Connecting => snapshot.Message ?? "Complete sign-in in your browser…",
            GuidianConnectionState.Loading => snapshot.Message ?? "Loading your Guidian account and focus…",
            GuidianConnectionState.Ready => Describe(snapshot),
            GuidianConnectionState.Expired => snapshot.Message ?? "Guidian needs a new sign-in.",
            GuidianConnectionState.Error => snapshot.Message ?? "Guidian is unavailable.",
            _ => snapshot.Message ?? string.Empty
        };

        bool busy = snapshot.State is GuidianConnectionState.Connecting or GuidianConnectionState.Loading;
        _connect.IsEnabled = !busy;
        _connect.Content = snapshot.State == GuidianConnectionState.Disconnected ? "Connect Guidian" : "Reconnect Guidian";
        _disconnect.IsEnabled = !busy && snapshot.State != GuidianConnectionState.Disconnected;
        _refresh.IsEnabled = !busy && snapshot.State is not (GuidianConnectionState.Disconnected or GuidianConnectionState.Expired);
    }

    private static string Describe(GuidianSnapshot snapshot)
    {
        string tier = snapshot.Account?.SubscriptionTier is { Length: > 0 } plan ? $" · {plan}" : string.Empty;
        string focus = snapshot.Focus is { } current ? $" · Focus: {current.Title}" : " · Keine fokussierte Aufgabe";
        string stale = snapshot.IsStale ? " · showing the last known focus" : string.Empty;
        return $"Connected{tier}{focus}{stale}.";
    }

    /// <summary>Runs one session operation with a timeout so a stalled network cannot pin the UI.</summary>
    private async Task RunAsync(Func<GuidianSession, CancellationToken, Task> operation, TimeSpan? allowance = null)
    {
        if (_disposed) return;
        _operation?.Cancel();
        var pending = new CancellationTokenSource(allowance ?? OperationAllowance);
        _operation = pending;
        Attach();
        try
        {
            await operation(_session(), pending.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            if (!_disposed)
                _status.Text = "Guidian did not finish in time, so the browser return was dropped. "
                    + "Click Connect Guidian again and leave the app running until sign-in completes.";
        }
        catch (Exception ex)
        {
            if (!_disposed) _status.Text = ex is AiConnectionException ? ex.Message : "The Guidian operation could not complete.";
        }
        finally
        {
            if (ReferenceEquals(_operation, pending)) _operation = null;
            pending.Dispose();
            if (!_disposed) Attach();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_attached != null) _attached.StateChanged -= OnStateChanged;
        _attached = null;
        // The session owns the connection, not this view. Closing Settings while the
        // browser is open must not close the loopback listener before the callback.
        // RunAsync still owns and disposes the bounded cancellation source.
        _operation = null;
    }
}

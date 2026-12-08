using System.Reflection;
using CanvasDesktop.Agent;
using CanvasDesktop.Ai.Guidian;

namespace CanvasDesktop.Tests;

public class GuidianConnectionPanelTests
{
    [Fact]
    public void ClosingSettingsDoesNotCancelAnInProgressSignIn()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var http = new HttpClient();
            using var session = new GuidianSession(http, new MemoryStore(), _ => { });
            var panel = new GuidianConnectionPanel(() => session);
            var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observed = default;
            Func<GuidianSession, CancellationToken, Task> signIn = (_, token) =>
            {
                observed = token;
                return complete.Task;
            };
            var run = typeof(GuidianConnectionPanel).GetMethod("RunAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var operation = (Task)run.Invoke(panel, [signIn, TimeSpan.FromMinutes(1)])!;
            Assert.True(observed.CanBeCanceled);
            panel.Dispose();
            Assert.False(observed.IsCancellationRequested);
            complete.SetResult();
            Assert.True(operation.Wait(TimeSpan.FromSeconds(5)));
        });

    private sealed class MemoryStore : IGuidianCredentialStore
    {
        public GuidianCredential? Load() => null;
        public void Save(GuidianCredential credential) { }
        public void Clear() { }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CanvasDesktop.Agent;
using CanvasDesktop.Ai;
using Xunit;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public class AgentChatPaneTests
{
    [Fact]
    public void Attach_EnablesComposerAndStreamsIntoTranscript()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            Pump();

            Assert.True(pane.IsSendEnabled);
            Assert.True(source.IsAttached);

            source.Engine.NoteSentPrompt("say hi");
            source.Emit("hello there\n");
            Pump();

            Assert.Equal(2, pane.Transcript.Items.Count);
            Assert.Contains(source.Engine.Snapshot(), e =>
                e.Role == ChatRole.Assistant && e.Text.Contains("hello there"));
        });
    }

    [Fact]
    public void Attach_ObserveMode_DisablesSendAndCancel()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(true).GetAwaiter().GetResult();
            Pump();

            Assert.False(pane.IsSendEnabled);
            Assert.False(pane.StopButton.IsEnabled);
            Assert.True(pane.Composer.IsEnabled);
            Assert.True(source.IsObserving);
        });
    }

    [Fact]
    public void Send_SendsComposerTextAndClearsIt()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            pane.Composer.Text = "  build the thing  ";

            Assert.True(pane.HandleComposerKey(Key.Enter, ModifierKeys.None));
            Pump();

            Assert.Equal("  build the thing  ", source.LastSent);
            Assert.Equal("", pane.Composer.Text);
        });
    }

    [Fact]
    public void ShiftEnter_DoesNotSend()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            pane.Composer.Text = "line";

            Assert.False(pane.HandleComposerKey(Key.Enter, ModifierKeys.Shift));
            Assert.Null(source.LastSent);
        });
    }

    [Fact]
    public void Stop_ForwardsCancelToSource()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            Pump();
            pane.StopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();

            Assert.Equal(1, source.CancelCount);
        });
    }

    [Fact]
    public void Clear_ResetsTranscript()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            source.Emit("history\n");
            Pump();
            Assert.NotEmpty(pane.Transcript.Items);

            pane.Clear();
            Pump();

            Assert.Empty(pane.Transcript.Items);
            Assert.Equal(1, source.ClearCount);
            Assert.True(source.IsAttached);
        });
    }

    [Fact]
    public void Composer_IsCappedAtTenThousandCharacters()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);

            Assert.Equal(10_000, pane.Composer.MaxLength);
        });
    }

    [Fact]
    public void Attach_NoLiveTerminal_ShowsSystemMessageAndKeepsInputDisabled()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource { AttachFailure = new InvalidOperationException("This agent has no live terminal.") };
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            Pump();

            Assert.False(pane.IsSendEnabled);
            Assert.Contains(source.Engine.Snapshot(), e =>
                e.Role == ChatRole.System && e.Text.Contains("no live terminal"));
        });
    }

    [Fact]
    public void Dispose_StopsSourceAndCancelsLifetime()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();

            pane.Dispose();

            Assert.True(source.Disposed);
        });
    }

    private static AgentChatPane CreatePane(FakeChatSource source)
        => new(new MockAgentSessionManager(), Guid.NewGuid(), new MockAgentSessionManager().DefaultAgent, source);

    private static void Pump()
        => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);

    private sealed class FakeChatSource : IChatTranscriptSource
    {
        private readonly List<bool> _attachModes = [];
        public ChatTranscriptEngine Engine { get; } = new();
        public event Action? Changed;
        public event Action<string>? StatusChanged { add { } remove { } }
        public bool IsAttached { get; private set; }
        public bool IsObserving { get; private set; }
        public string? LastSent { get; private set; }
        public int CancelCount { get; private set; }
        public int ClearCount { get; private set; }
        public bool Disposed { get; private set; }
        public Exception? AttachFailure { get; init; }
        public IReadOnlyList<bool> AttachModes => _attachModes;

        public Task Attach(bool observe, CancellationToken cancellation = default)
        {
            if (AttachFailure != null) throw AttachFailure;
            IsObserving = observe;
            _attachModes.Add(observe);
            IsAttached = true;
            Changed?.Invoke();
            return Task.CompletedTask;
        }

        public Task SendAsync(string text, CancellationToken cancellation = default)
        {
            LastSent = text;
            return Task.CompletedTask;
        }

        public Task CancelAsync(CancellationToken cancellation = default)
        {
            CancelCount++;
            Engine.Cancel();
            Changed?.Invoke();
            return Task.CompletedTask;
        }

        public void Clear()
        {
            ClearCount++;
            Engine.Reset();
            Changed?.Invoke();
        }

        public void Disconnect()
        {
            IsAttached = false;
            Changed?.Invoke();
        }

        public void Dispose() => Disposed = true;

        public void Emit(string text)
        {
            Engine.Feed(text);
            Changed?.Invoke();
        }
    }
}

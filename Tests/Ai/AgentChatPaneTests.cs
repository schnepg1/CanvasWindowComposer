using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CanvasDesktop.Agent;
using CanvasDesktop.Ai;
using Xunit;
using Xunit.Abstractions;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public class AgentChatPaneTests
{
    private readonly ITestOutputHelper _output;

    public AgentChatPaneTests(ITestOutputHelper output) => _output = output;
    [Fact]
    public async Task ChatTranscriptSource_WatchThenTakeControl_RemainsAttached()
    {
        var card = Guid.NewGuid();
        var manager = new MockAgentSessionManager();
        manager.Terminals[card] = MockAgentSessionManager.Live(card);
        var firstStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using var source = new HerdrChatTranscriptSource(manager, card, connect: (observe, _) =>
            Task.FromResult<HerdrChatTranscriptSource.IChatTransport>(
                new TestChatTransport(observe, Interlocked.Increment(ref calls) == 1,
                    firstStopped, releaseFirst, secondStarted)));

        var watch = source.Attach(true);
        Assert.True(source.IsAttached);
        Assert.True(source.IsObserving);
        var control = source.Attach(false);
        await firstStopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(secondStarted.Task.IsCompleted);
        releaseFirst.SetResult();
        await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await watch.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(source.IsAttached);
        Assert.False(source.IsObserving);
        source.Disconnect();
        await control.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ChatTranscriptSource_CompletedPumpFlushesPartialOutputBeforeDetached()
    {
        var card = Guid.NewGuid();
        var manager = new MockAgentSessionManager();
        manager.Terminals[card] = MockAgentSessionManager.Live(card);
        using var source = new HerdrChatTranscriptSource(manager, card, connect: (_, _) =>
            Task.FromResult<HerdrChatTranscriptSource.IChatTransport>(new EndingChatTransport()));
        await source.Attach(false);
        var entries = source.Engine.Snapshot();
        Assert.Equal("partial", Assert.Single(entries, e => e.Role == ChatRole.History).Text);
        Assert.Equal("Detached", entries.Last().Text);
    }

    private sealed class EndingChatTransport : HerdrChatTranscriptSource.IChatTransport
    {
        public bool IsObserver => false;
        public Task Pump(Func<byte[], Task> output, Func<int, int, Task> resized, CancellationToken cancellation)
            => output(System.Text.Encoding.UTF8.GetBytes("partial"));
        public Task Send(byte[] bytes, CancellationToken cancellation) => Task.CompletedTask;
        public void Dispose() { }
    }

    [Fact]
    public async Task ChatTranscriptSource_ErrorFlushesPartialOutputBeforeError()
    {
        var card = Guid.NewGuid();
        var manager = new MockAgentSessionManager();
        manager.Terminals[card] = MockAgentSessionManager.Live(card);
        using var source = new HerdrChatTranscriptSource(manager, card, connect: (_, _) =>
            Task.FromResult<HerdrChatTranscriptSource.IChatTransport>(new ErrorChatTransport()));

        await source.Attach(false);

        var entries = source.Engine.Snapshot();
        Assert.Equal("partial \uFFFD", Assert.Single(entries, e => e.Role == ChatRole.History).Text);
        Assert.Equal("The agent terminal was stopped.", entries.Last().Text);
    }

    private sealed class ErrorChatTransport : HerdrChatTranscriptSource.IChatTransport
    {
        public bool IsObserver => false;
        public async Task Pump(Func<byte[], Task> output, Func<int, int, Task> resized, CancellationToken cancellation)
        {
            await output([.. System.Text.Encoding.UTF8.GetBytes("partial "), 0xC3]);
            throw new System.IO.EndOfStreamException();
        }
        public Task Send(byte[] bytes, CancellationToken cancellation) => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class TestChatTransport(bool observe, bool first, TaskCompletionSource stopped,
        TaskCompletionSource release, TaskCompletionSource started) : HerdrChatTranscriptSource.IChatTransport
    {
        public bool IsObserver => observe;
        public async Task Pump(Func<byte[], Task> output, Func<int, int, Task> resized, CancellationToken cancellation)
        {
            if (!first) started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, cancellation); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                if (first) { stopped.TrySetResult(); await release.Task; }
                throw;
            }
        }
        public Task Send(byte[] bytes, CancellationToken cancellation) => Task.CompletedTask;
        public void Dispose() { }
    }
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

    [Fact]
    public void EntryView_RendersSelectableReadOnlyTextAndCopiesThePlainPayload()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView
            {
                Entry = Entry(ChatRole.Assistant, "Use `code` here.\n\n```cs\nvar x = 1;\n```")
            };

            Assert.Equal(2, view.BlockVisuals.Count);
            var text = Assert.IsType<System.Windows.Controls.RichTextBox>(view.BlockVisuals[0]);
            Assert.True(text.IsReadOnly);
            Assert.True(text.IsReadOnlyCaretVisible);
            Assert.False(System.Windows.Controls.SpellCheck.GetIsEnabled(text));
            Assert.Equal("Use code here.\n\nvar x = 1;", view.MessageCopyPayload);
            Assert.Equal(["var x = 1;"], view.CodeBlocks);
        });
    }

    [Fact]
    public void EntryView_MessageCopyWritesThePayloadAndShowsCopied()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            string? written = null;
            var view = new AgentChatEntryView
            {
                Entry = Entry(ChatRole.Assistant, "one **two** three"),
                ClipboardWriter = text => { written = text; return true; }
            };

            Assert.True(view.CopyMessageText());
            Assert.Equal("one two three", written);
            Assert.Equal("Copied", view.CopyButton.Content);
        });
    }

    [Fact]
    public void EntryView_CodeCopyWritesOnlyThatBlock()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var written = new List<string>();
            var view = new AgentChatEntryView
            {
                Entry = Entry(ChatRole.Assistant, "```cs\nfirst();\n```\n\nafter\n\n```cs\nsecond();\n```"),
                ClipboardWriter = text => { written.Add(text); return true; }
            };

            Assert.True(view.CopyCodeText(1));
            Assert.Equal(["second();"], written);
            Assert.False(view.CopyCodeText(2));
        });
    }

    [Fact]
    public void EntryView_ClipboardFailureDoesNotThrow()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView
            {
                Entry = Entry(ChatRole.Assistant, "answer"),
                ClipboardWriter = _ => throw new System.Runtime.InteropServices.COMException("clipboard is locked")
            };

            Assert.False(view.CopyMessageText());
            Assert.Equal("Copy", view.CopyButton.Content);
        });
    }

    [Fact]
    public void EntryView_StreamingAppendKeepsClosedBlockVisuals()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var id = Guid.NewGuid();
            var view = new AgentChatEntryView
            {
                Entry = new ChatEntry(id, ChatRole.Assistant, ChatDelivery.None, "Alpha\n\nBeta", true, false)
            };
            var firstBlock = view.BlockVisuals[0];

            view.Entry = new ChatEntry(id, ChatRole.Assistant, ChatDelivery.None,
                "Alpha\n\nBeta\n\nGamma", true, false);

            Assert.Same(firstBlock, view.BlockVisuals[0]);
            Assert.Equal(3, view.BlockVisuals.Count);
            // The closed first block is reused; only the open block and the new one are built.
            Assert.Equal(2, view.RebuiltBlockVisuals);
        });
    }

    [Fact]
    public void EntryView_UserMessageIsARightAlignedNarrowBubble()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView
            {
                Entry = Entry(ChatRole.User, new string('x', 400))
            };
            view.Measure(new Size(500, 800));
            view.Arrange(new Rect(0, 0, 500, 800));
            view.UpdateLayout();

            Assert.Equal(ChatRowLayout.User, view.Layout);
            Assert.NotNull(view.Bubble);
            Assert.Equal(new Thickness(0), view.Bubble!.BorderThickness);
            Assert.Equal(HorizontalAlignment.Right, view.Bubble.HorizontalAlignment);
            Assert.True(view.Bubble.ActualWidth <= 500 * AgentChatLayout.UserBubbleWidthRatio + 1,
                $"bubble width {view.Bubble.ActualWidth}");
            Assert.True(view.Bubble.ActualWidth > 0);
        });
    }

    [Fact]
    public void EntryView_StreamingDeltaKeepsTheCopiedLabel()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var id = Guid.NewGuid();
            var view = new AgentChatEntryView
            {
                Entry = new ChatEntry(id, ChatRole.Assistant, ChatDelivery.None, "one", true, false),
                ClipboardWriter = _ => true
            };
            Assert.True(view.CopyMessageText());
            Assert.Equal("Copied", view.CopyButton.Content);

            view.Entry = new ChatEntry(id, ChatRole.Assistant, ChatDelivery.None, "one two", true, false);

            Assert.Equal("Copied", view.CopyButton.Content);
        });
    }

    [Fact]
    public void EntryView_TextHostIsKeyboardReachable()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView { Entry = Entry(ChatRole.Assistant, "answer") };

            var host = Assert.IsType<System.Windows.Controls.RichTextBox>(Assert.Single(view.BlockVisuals));
            Assert.True(host.IsTabStop);
            Assert.True(host.Focusable);
            Assert.True(host.IsReadOnly);
            Assert.True(host.IsReadOnlyCaretVisible);
        });
    }

    [Fact]
    public void EntryView_ShortPromptBubbleSizesToItsText()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView { Entry = Entry(ChatRole.User, "hi") };
            view.Measure(new Size(500, 800));
            view.Arrange(new Rect(0, 0, 500, 800));
            view.UpdateLayout();

            Assert.NotNull(view.Bubble);
            Assert.True(view.Bubble!.ActualWidth > 0);
            Assert.True(view.Bubble.ActualWidth < 160, $"bubble width {view.Bubble.ActualWidth}");
            Assert.Equal(HorizontalAlignment.Right, view.Bubble.HorizontalAlignment);
        });
    }

    [Fact]
    public void EntryView_AssistantMessageIsBorderlessAndFullWidth()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView { Entry = Entry(ChatRole.Assistant, "plain answer") };

            Assert.Equal(ChatRowLayout.Assistant, view.Layout);
            Assert.Null(view.Bubble);
            Assert.DoesNotContain(LogicalDescendants(view), element => element is Border);
            Assert.Equal(HorizontalAlignment.Stretch, view.HorizontalAlignment);
        });
    }

    [Fact]
    public void EntryView_ToolRowIsOneThinLineWithoutBlocks()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView
            {
                Entry = Entry(ChatRole.Tool, "\u23FA ran a tool\nsecond line")
            };

            Assert.Equal(ChatRowLayout.Tool, view.Layout);
            Assert.Null(view.Bubble);
            Assert.Empty(view.BlockVisuals);
            Assert.NotNull(view.LineSummary);
            Assert.Equal("\u23FA ran a tool", view.LineSummary!.Text);
            Assert.DoesNotContain('\n', view.LineSummary.Text);
        });
    }

    [Fact]
    public void EntryView_SystemRowIsAThinRowWithoutCopy()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView { Entry = Entry(ChatRole.System, "No live terminal") };

            Assert.Equal(ChatRowLayout.Tool, view.Layout);
            Assert.Equal(Visibility.Collapsed, view.CopyButton.Visibility);
            Assert.Equal("No live terminal", view.LineSummary!.Text);
        });
    }

    [Fact]
    public void EntryView_RendersEveryMarkdownBlockKind()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView
            {
                Entry = Entry(ChatRole.Assistant,
                    "# Title\n\n**bold**\n\n- one\n\n> quote\n\n---\n\n| a | b |\n| --- | --- |\n| 1 | 2 |\n\n```cs\nx\n```")
            };

            Assert.Equal(7, view.BlockVisuals.Count);
            Assert.IsType<System.Windows.Controls.RichTextBox>(view.BlockVisuals[0]);
            Assert.IsType<System.Windows.Controls.RichTextBox>(view.BlockVisuals[1]);
            Assert.IsType<System.Windows.Controls.RichTextBox>(view.BlockVisuals[2]);
            Assert.IsType<Border>(view.BlockVisuals[4]);
            Assert.IsType<Border>(view.BlockVisuals[5]);
            Assert.IsType<Border>(view.BlockVisuals[6]);
        });
    }

    [Fact]
    public void EntryView_LinkIsAHyperlinkThatNavigatesExternally()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView
            {
                Entry = Entry(ChatRole.Assistant, "see [docs](https://example.com/docs) now")
            };

            var host = Assert.IsType<System.Windows.Controls.RichTextBox>(Assert.Single(view.BlockVisuals));
            var paragraph = Assert.IsType<System.Windows.Documents.Paragraph>(host.Document.Blocks.FirstBlock);
            var link = paragraph.Inlines.OfType<System.Windows.Documents.Hyperlink>().Single();

            Assert.Equal(new Uri("https://example.com/docs"), link.NavigateUri);
            Assert.Equal("docs", link.Inlines.OfType<System.Windows.Documents.Run>().Single().Text);
        });
    }

    [Fact]
    public void EntryView_HighlightsCodeButCopyStaysRaw()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            const string code = "var x = 1; // note";
            string? written = null;
            var view = new AgentChatEntryView
            {
                Entry = Entry(ChatRole.Assistant, "```cs\n" + code + "\n```"),
                ClipboardWriter = text => { written = text; return true; }
            };

            var border = Assert.IsType<Border>(Assert.Single(view.BlockVisuals));
            var grid = Assert.IsType<Grid>(border.Child);
            var host = Assert.IsType<System.Windows.Controls.RichTextBox>(grid.Children[0]);
            var paragraph = Assert.IsType<System.Windows.Documents.Paragraph>(host.Document.Blocks.FirstBlock);
            Assert.True(paragraph.Inlines.Count > 1);

            Assert.True(view.CopyCodeText(0));
            Assert.Equal(code, written);
        });
    }

    [Fact]
    public void Transcript_StaysVirtualizedWithFiveHundredEntries()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            for (int index = 0; index < 500; index++) source.Engine.NoteSentPrompt("prompt " + index);
            Pump();

            Assert.Equal(500, pane.Transcript.Items.Count);
            Assert.True(VirtualizingPanel.GetIsVirtualizing(pane.Transcript));
            Assert.Equal(VirtualizationMode.Recycling, VirtualizingPanel.GetVirtualizationMode(pane.Transcript));
            Assert.Equal(ScrollBarVisibility.Disabled,
                ScrollViewer.GetHorizontalScrollBarVisibility(pane.Transcript));
            Assert.Equal("prompt 0", Assert.IsType<ChatEntry>(pane.Transcript.Items[0]).Text);
        });
    }

    [Fact]
    public void Transcript_FiveHundredEntriesWithThreeBlocksEachAreMeasured()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            var host = new Grid { Width = 640, Height = 480 };
            host.Children.Add(pane.Visual);
            host.Measure(new Size(640, 480));
            host.Arrange(new Rect(0, 0, 640, 480));
            host.UpdateLayout();

            long before = GC.GetTotalMemory(forceFullCollection: true);
            var build = Stopwatch.StartNew();
            // 250 prompts plus 250 answers give the 500-entry transcript of the accept line.
            for (int index = 0; index < 250; index++)
            {
                source.Engine.NoteSentPrompt("prompt " + index);
                source.Engine.Feed("Answer paragraph one.\n\nAnswer with `code` and **bold**.\n\n```cs\nvar x = 1;\n```\n");
            }
            Pump();
            host.UpdateLayout();
            Pump();
            host.UpdateLayout();
            build.Stop();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long after = GC.GetTotalMemory(forceFullCollection: true);

            int realized = 0;
            int hosts = 0;
            for (int index = 0; index < pane.Transcript.Items.Count; index++)
            {
                if (pane.Transcript.ItemContainerGenerator.ContainerFromIndex(index) is not DependencyObject container)
                    continue;
                realized++;
                hosts += CountVisualDescendants<System.Windows.Controls.RichTextBox>(container);
            }

            var scroll = Stopwatch.StartNew();
            pane.Transcript.ScrollIntoView(pane.Transcript.Items[pane.Transcript.Items.Count - 1]);
            host.UpdateLayout();
            scroll.Stop();

            _output.WriteLine(
                $"CHAT_MEASURE entries={pane.Transcript.Items.Count} engine={source.Engine.Snapshot().Count} "
                + $"truncated={source.Engine.Snapshot().Any(entry => entry.Truncated)} assistantBlocks=3 "
                + $"buildMs={build.ElapsedMilliseconds} scrollMs={scroll.ElapsedMilliseconds} "
                + $"realized={realized} textHosts={hosts} managedKb={(after - before) / 1024}");

            Assert.Equal(500, pane.Transcript.Items.Count);
            Assert.True(realized is > 0 and < 100, $"realized containers: {realized}");
            Assert.True(build.Elapsed < TimeSpan.FromSeconds(60), $"build took {build.Elapsed}");
        });
    }

    private static int CountVisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = 0;
        int children = VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < children; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T) count++;
            count += CountVisualDescendants<T>(child);
        }
        return count;
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var nested in LogicalDescendants(child)) yield return nested;
        }
    }

    private static ChatEntry Entry(ChatRole role, string text) =>
        new(Guid.NewGuid(), role, ChatDelivery.None, text, false, false);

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

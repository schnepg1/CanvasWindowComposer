using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CanvasDesktop.Agent;
using CanvasDesktop.CanvasView;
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

    [Fact]
    public void EntryView_ToolStepShowsGlyphLabelAndDuration()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var started = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var id = Guid.NewGuid();
            var view = new AgentChatEntryView
            {
                Entry = new ChatEntry(id, ChatRole.Tool, ChatDelivery.None, "\u23FA dotnet test\nline two",
                    false, false, ChatToolStepState.Running, started)
            };

            Assert.Equal("\u23FA dotnet test", view.ToolStepLabel);
            Assert.StartsWith("Running ", view.ToolStepDuration);

            view.RefreshElapsed(started.AddMilliseconds(1200));
            Assert.Equal("Running 1.2 s", view.ToolStepDuration);

            view.Entry = new ChatEntry(id, ChatRole.Tool, ChatDelivery.None, "\u23FA dotnet test\nline two",
                false, false, ChatToolStepState.Done, started, started.AddMilliseconds(3400));
            Assert.Equal("3.4 s", view.ToolStepDuration);
        });
    }

    [Fact]
    public void EntryView_ToolStepExpandsToSelectableOutputAndKeepsItsStateAcrossDeltas()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var started = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var id = Guid.NewGuid();
            var view = new AgentChatEntryView
            {
                Entry = new ChatEntry(id, ChatRole.Tool, ChatDelivery.None, "\u23FA build\nline two",
                    false, false, ChatToolStepState.Running, started)
            };
            Assert.False(view.ToolExpanded);
            Assert.Null(view.ToolOutput);

            view.ToolToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            Assert.True(view.ToolExpanded);
            Assert.NotNull(view.ToolOutput);
            Assert.True(view.ToolOutput!.IsReadOnly);
            Assert.Contains("line two", DocumentText(view.ToolOutput));

            // A new delta on the same entry keeps the fold-out open.
            view.Entry = new ChatEntry(id, ChatRole.Tool, ChatDelivery.None, "\u23FA build\nline two\nline three",
                false, false, ChatToolStepState.Running, started);

            Assert.True(view.ToolExpanded);
            Assert.Contains("line three", DocumentText(view.ToolOutput!));
        });
    }

    [Fact]
    public void EntryView_FailedToolStepKeepsItsStateWhileCollapsed()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var started = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var view = new AgentChatEntryView
            {
                Entry = new ChatEntry(Guid.NewGuid(), ChatRole.Tool, ChatDelivery.None, "\u2717 build failed",
                    false, false, ChatToolStepState.Failed, started, started.AddSeconds(1))
            };

            Assert.Equal(ChatToolStepState.Failed, view.ToolState);
            Assert.False(view.ToolExpanded);
            Assert.Equal("\u2717 build failed", view.ToolStepLabel);
            Assert.Equal("Failed \u00B7 1.0 s", view.ToolStepDuration);
        });
    }

    [Fact]
    public void EntryView_ActionsAreHiddenWhileStreamingAndCopyStays()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var id = Guid.NewGuid();
            var view = new AgentChatEntryView
            {
                Entry = new ChatEntry(id, ChatRole.Assistant, ChatDelivery.None, "partial", true, false)
            };

            Assert.Equal(Visibility.Collapsed, view.RetryButton.Visibility);
            Assert.Equal(Visibility.Collapsed, view.EditButton.Visibility);
            Assert.Equal(Visibility.Collapsed, view.ForkButton.Visibility);
            Assert.Equal(Visibility.Visible, view.CopyButton.Visibility);

            view.Entry = new ChatEntry(id, ChatRole.Assistant, ChatDelivery.None, "finished", false, false);
            Assert.Equal(Visibility.Visible, view.RetryButton.Visibility);
            Assert.Equal(Visibility.Visible, view.ForkButton.Visibility);
            Assert.Equal(Visibility.Collapsed, view.EditButton.Visibility);

            view.ActionsEnabled = false;
            Assert.Equal(Visibility.Collapsed, view.RetryButton.Visibility);
            Assert.Equal(Visibility.Visible, view.CopyButton.Visibility);
        });
    }

    [Fact]
    public void EntryView_UserRowOffersEditAndNoRetry()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView { Entry = Entry(ChatRole.User, "ask something") };

            Assert.Equal(Visibility.Visible, view.EditButton.Visibility);
            Assert.Equal(Visibility.Collapsed, view.RetryButton.Visibility);
            Assert.Equal(Visibility.Visible, view.ForkButton.Visibility);
        });
    }

    [Fact]
    public void EntryView_ApprovalCardIsDisplayOnly()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView
            {
                Entry = new ChatEntry(Guid.NewGuid(), ChatRole.User, ChatDelivery.ConfirmationRequired,
                    "run the build", false, false, PendingCommand: "dotnet build CanvasDesktop.slnx")
            };

            Assert.NotNull(view.ApprovalCard);
            // No Approve/Deny control exists: the card cannot report a decision.
            Assert.DoesNotContain(LogicalDescendants(view.ApprovalCard!), element => element is Button);
            string text = DescendantText(view.ApprovalCard!);
            Assert.Contains("dotnet build CanvasDesktop.slnx", text);
            Assert.Contains("no approval channel", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("records no decision", text, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void EntryView_ApprovalCardWithoutACommandStillShowsTheNotice()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView
            {
                Entry = new ChatEntry(Guid.NewGuid(), ChatRole.User, ChatDelivery.ConfirmationRequired,
                    "run it", false, false)
            };

            Assert.NotNull(view.ApprovalCard);
            string text = DescendantText(view.ApprovalCard!);
            Assert.Contains("not available", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("no approval channel", text, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Pane_ConfirmationRequiredCarriesTheCommandWithoutADecision()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            source.Engine.NoteSentPrompt("run it");
            source.Engine.MarkSendResult(ChatDelivery.ConfirmationRequired,
                "Delivery could not be confirmed.", "rm -rf build");
            pane.Refresh();

            var user = Assert.Single(pane.Transcript.Items.OfType<ChatEntry>(), entry => entry.Role == ChatRole.User);
            Assert.Equal(ChatDelivery.ConfirmationRequired, user.Delivery);
            Assert.Equal("rm -rf build", user.PendingCommand);
        });
    }

    [Fact]
    public void Pane_RetrySendsThePrecedingPromptOnceAndMarksTheAnswerSuperseded()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            source.Engine.NoteSentPrompt("say hi");
            source.Emit("hello\n");
            Pump();
            var answer = Assert.Single(source.Engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);

            pane.RetryEntryAsync(answer).GetAwaiter().GetResult();
            Pump();

            Assert.Equal("say hi", source.LastSent);
            Assert.Equal(1, source.SendCount);
            var user = Assert.Single(source.Engine.Snapshot(), entry => entry.Role == ChatRole.User);
            Assert.Equal("say hi", user.Text);
            Assert.True(Assert.Single(source.Engine.Snapshot(), entry => entry.Role == ChatRole.Assistant).Superseded);
        });
    }

    [Fact]
    public void Pane_EditLoadsThePromptAndTruncatesThatTurnOnSend()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            source.Engine.NoteSentPrompt("old prompt");
            source.Emit("old answer\n");
            Pump();
            var user = Assert.Single(source.Engine.Snapshot(), entry => entry.Role == ChatRole.User);

            pane.EditEntry(user);
            Assert.Equal("old prompt", pane.Composer.Text);

            pane.Composer.Text = "new prompt";
            Assert.True(pane.HandleComposerKey(Key.Enter, ModifierKeys.None));
            Pump();
            pane.Refresh();

            Assert.Equal("new prompt", source.LastSent);
            Assert.DoesNotContain(source.Engine.Snapshot(), entry => entry.Text.Contains("old"));
            Assert.DoesNotContain(pane.Transcript.Items.OfType<ChatEntry>(), entry => entry.Text.Contains("old"));
        });
    }

    [Fact]
    public void Pane_AnAbandonedEditDoesNotTruncateALaterPrompt()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            source.Engine.NoteSentPrompt("old prompt");
            source.Emit("old answer\n");
            Pump();
            var user = Assert.Single(source.Engine.Snapshot(), entry => entry.Role == ChatRole.User);

            // Edit, then leave the edit unfinished: detach and watch the same pane again.
            pane.EditEntry(user);
            Assert.Equal("old prompt", pane.Composer.Text);
            pane.Disconnect();
            pane.Attach(true).GetAwaiter().GetResult();
            pane.Disconnect();
            pane.Attach(false).GetAwaiter().GetResult();

            pane.Composer.Text = "unrelated prompt";
            Assert.True(pane.HandleComposerKey(Key.Enter, ModifierKeys.None));
            Pump();
            pane.Refresh();

            // The stale edit must not have truncated the first turn.
            Assert.Equal("unrelated prompt", source.LastSent);
            Assert.Equal(2, pane.Transcript.Items.Count);
            Assert.Contains(source.Engine.Snapshot(), entry => entry.Text == "old prompt");
            Assert.Contains(source.Engine.Snapshot(), entry => entry.Text.Contains("old answer"));
        });
    }

    [Fact]
    public void Pane_ClearingTheComposerCancelsTheEdit()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            source.Engine.NoteSentPrompt("old prompt");
            source.Emit("old answer\n");
            Pump();
            var user = Assert.Single(source.Engine.Snapshot(), entry => entry.Role == ChatRole.User);

            pane.EditEntry(user);
            pane.Composer.Text = "";
            pane.Composer.Text = "fresh prompt";
            Assert.True(pane.HandleComposerKey(Key.Enter, ModifierKeys.None));
            Pump();

            Assert.Equal("fresh prompt", source.LastSent);
            Assert.Contains(source.Engine.Snapshot(), entry => entry.Text == "old prompt");
        });
    }

    [Fact]
    public void Pane_ForkPassesThePrefixAndLeavesTheTranscriptUnchanged()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            source.Engine.NoteSentPrompt("fix the build");
            source.Emit("looking at it\n");
            Pump();
            string? forked = null;
            pane.ForkHandler = prefix => forked = prefix;
            var before = source.Engine.Snapshot().Select(entry => entry.Text).ToArray();
            var answer = Assert.Single(source.Engine.Snapshot(), entry => entry.Role == ChatRole.Assistant);

            pane.ForkEntry(answer);

            Assert.NotNull(forked);
            Assert.Contains("User: fix the build", forked);
            Assert.Contains("Assistant: looking at it", forked);
            Assert.Equal(before, source.Engine.Snapshot().Select(entry => entry.Text).ToArray());
        });
    }

    [Fact]
    public void Pane_ChangedFileStripShowsCountsAndOpensADiffBlock()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cwc-chat-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "src"));
            string file = System.IO.Path.Combine(root, "src", "App.cs");
            System.IO.File.WriteAllText(file, "class App {}");
            try
            {
                var source = new FakeChatSource();
                using var pane = CreatePane(source);
                pane.WorkingFolder = root;
                string? opened = null;
                pane.FileOpener = path => { opened = path; return true; };
                pane.Attach(false).GetAwaiter().GetResult();

                source.Engine.NoteSentPrompt("fix it");
                source.Emit("\u23FA apply patch\n+++ b/src/App.cs\n@@ -1 +1 @@\n-old\n+new\n");
                source.Engine.Tick(DateTimeOffset.UtcNow.AddSeconds(1));
                pane.Refresh();

                Assert.Equal(Visibility.Visible, pane.FileStrip.Visibility);
                var chip = Assert.Single(pane.FileChips);
                Assert.Contains("App.cs", chip.Content?.ToString());

                chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();
                // A second click on the same chip must not duplicate the diff row.
                chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump();

                Assert.Equal(file, opened);
                var diff = Assert.Single(source.Engine.Snapshot(), entry => entry.Role == ChatRole.FileDiff);
                Assert.Contains("```diff", diff.Text);
                Assert.Contains("Changes in src/App.cs", diff.Text);
            }
            finally
            {
                System.IO.Directory.Delete(root, recursive: true);
            }
        });
    }

    [Fact]
    public void Pane_ChangedFilePathCannotEscapeTheWorkingFolder()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.WorkingFolder = System.IO.Path.GetTempPath();

            Assert.Null(pane.ResolveFilePath("../outside.txt"));
            Assert.Null(pane.ResolveFilePath("src/../../outside.txt"));
            Assert.Null(pane.ResolveFilePath("C:/Windows/win.ini"));
            Assert.Null(pane.ResolveFilePath("missing-file.txt"));
        });
    }

    [Fact]
    public void Pane_ChipWithoutAWorkingFolderSaysSoPlainly()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            string? status = null;
            pane.StatusChanged += message => status = message;
            pane.Attach(false).GetAwaiter().GetResult();
            source.Engine.NoteSentPrompt("fix it");
            source.Emit("\u23FA apply patch\n+++ b/src/App.cs\n@@ -1 +1 @@\n-old\n+new\n");
            source.Engine.Tick(DateTimeOffset.UtcNow.AddSeconds(1));
            pane.Refresh();

            Assert.Null(pane.WorkingFolder);
            var chip = Assert.Single(pane.FileChips);
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();

            Assert.NotNull(status);
            Assert.Contains("no working folder", status);
            Assert.DoesNotContain("outside the card folder", status);
        });
    }

    [Fact]
    public void EntryView_CancelledToolStepIsNotDone()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var started = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var view = new AgentChatEntryView
            {
                Entry = new ChatEntry(Guid.NewGuid(), ChatRole.Tool, ChatDelivery.None,
                    "\u23FA dotnet test\nline two", false, false, ChatToolStepState.Cancelled,
                    started, started.AddSeconds(12))
            };

            Assert.Equal(ChatToolStepState.Cancelled, view.ToolState);
            Assert.Equal("\u23FA dotnet test", view.ToolStepLabel);
            Assert.Equal("Cancelled \u00B7 12 s", view.ToolStepDuration);
        });
    }

    [Fact]
    public void EntryView_UserBubbleFitsItsActionRow()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView { Entry = Entry(ChatRole.User, "hi") };
            var host = new Border { Width = 500, Height = 200, Child = view };
            host.Measure(new Size(500, 200));
            host.Arrange(new Rect(0, 0, 500, 200));
            view.UpdateLayout();

            var bubble = Assert.IsType<Border>(view.Bubble);
            Assert.True(view.ActionRowWidth > 0, "the action row must report a width");
            // A one-word prompt used to get a 60 px bubble around a 106 px action row.
            Assert.True(bubble.Width >= view.ActionRowWidth,
                $"bubble {bubble.Width} must fit the action row {view.ActionRowWidth}");

            // Hiding Fork shrinks the row, and the bubble must follow.
            double withFork = bubble.Width;
            view.ForkVisible = false;
            view.UpdateLayout();
            Assert.True(bubble.Width < withFork,
                $"bubble stayed {bubble.Width} after the Fork button was hidden");
            Assert.True(bubble.Width >= view.ActionRowWidth);

            // The wider "Copied" label must also refit the bubble.
            double beforeCopy = bubble.Width;
            view.ClipboardWriter = _ => true;
            Assert.True(view.CopyMessageText());
            Assert.Equal("Copied", view.CopyButton.Content);
            Assert.True(bubble.Width >= beforeCopy);
            Assert.True(bubble.Width >= view.ActionRowWidth);
        });
    }

    [Fact]
    public void Pane_ChatFontSizeRefitsThePromptBubble()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var view = new AgentChatEntryView
            {
                Entry = Entry(ChatRole.User, "a prompt that is long enough to measure its own width")
            };
            var host = new Border { Width = 500, Height = 200, Child = view };
            TextElement.SetFontSize(host, 13);
            host.Measure(new Size(500, 200));
            host.Arrange(new Rect(0, 0, 500, 200));
            view.UpdateLayout();
            var bubble = Assert.IsType<Border>(view.Bubble);
            double before = bubble.Width;

            TextElement.SetFontSize(host, 22);
            view.RefreshFontMetrics();
            host.Measure(new Size(500, 200));
            host.Arrange(new Rect(0, 0, 500, 200));
            view.UpdateLayout();

            Assert.True(before > 0);
            Assert.True(bubble.Width > before,
                $"bubble stayed {bubble.Width} after the chat font grew from 13 to 22");

            // The pane reads the chat size, and its setter clamps to the chat range.
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.FontSize = 999;
            Assert.Equal(AgentCardScale.MaximumChatFontSize, pane.FontSize, 3);
            Assert.Equal(AgentCardScale.MaximumChatFontSize, pane.Transcript.FontSize, 3);
        });
    }

    [Theory]
    [InlineData(248, 180)]
    [InlineData(260, 194)]
    [InlineData(260, 224)]
    [InlineData(600, 500)]
    public void Drawer_LeavesRoomForTranscriptAndAllComposerActions(int width, int height)
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            var herdr = new MockAgentSessionManager();
            using var overlay = new AgentTerminalOverlayWindow(herdr, Guid.NewGuid(), herdr.DefaultAgent,
                customPane: pane, mode: AgentConsoleMode.Chat, onDock: () => { });
            pane.Attach(false).GetAwaiter().GetResult();
            source.Engine.NoteSentPrompt("Check the shot list against the latest script.");
            source.Emit("I updated the shot list. The courtyard scene starts at dusk, and the lantern appears in both reverse shots.\n");
            source.Engine.MarkSendResult(ChatDelivery.Accepted);
            source.Engine.Tick(DateTimeOffset.UtcNow.AddSeconds(2));
            pane.Refresh();
            pane.Composer.Text = "Review the scene\nwith the latest\nchanges and the\nnew lighting.";
            var root = (FrameworkElement)overlay.Content;
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            Pump();
            root.UpdateLayout();
            Assert.Equal("Attach a file as context", System.Windows.Automation.AutomationProperties.GetName(pane.AttachButton));
            Assert.True(pane.AttachButton.IsTabStop && pane.AttachButton.Focusable);
            Assert.True(pane.Transcript.ActualHeight >= 30, $"transcript: {pane.Transcript.ActualHeight}");
            Assert.True(pane.Composer.ActualWidth >= width - 40);
            Rect Box(FrameworkElement element) => element.TransformToAncestor(root)
                .TransformBounds(new Rect(element.RenderSize));
            var attach = Box(pane.AttachButton);
            var send = Box(pane.SendButton);
            Assert.True(attach.Right < send.Left);
            Assert.True(Box(pane.Composer).Bottom <= send.Top);
            Assert.True(attach.Left >= 0 && send.Right <= width && send.Bottom <= height);
        });
    }

    [Fact]
    public void Pane_StopIsOnlyEnabledWhileABusyTurnRuns()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            Assert.True(pane.IsSendEnabled);
            Assert.False(pane.IsStopEnabled);
            Assert.Equal(Visibility.Visible, pane.SendButton.Visibility);
            Assert.Equal(Visibility.Collapsed, pane.StopButton.Visibility);

            source.Engine.NoteSentPrompt("q");
            pane.Refresh();
            Assert.False(pane.IsSendEnabled);
            Assert.True(pane.IsStopEnabled);
            Assert.Equal(Visibility.Collapsed, pane.SendButton.Visibility);
            Assert.Equal(Visibility.Visible, pane.StopButton.Visibility);
            Assert.Equal("Thinking…", pane.StatusText);
            Assert.True(pane.IsBusyTimerRunning);

            source.Emit("first line\n");
            source.Engine.MarkSendResult(ChatDelivery.Accepted);
            pane.Refresh();
            Assert.StartsWith("Working ", pane.StatusText);

            source.Engine.Tick(DateTimeOffset.UtcNow.AddSeconds(2));
            pane.Refresh();
            Assert.True(pane.IsSendEnabled);
            Assert.False(pane.IsStopEnabled);
            Assert.StartsWith("Answered in ", pane.StatusText);
            Assert.NotNull(pane.LastTurnDuration);
            Assert.False(pane.IsBusyTimerRunning);
        });
    }

    [Fact]
    public void Pane_BusyTimerStopsOnDisconnectAndDispose()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            source.Engine.NoteSentPrompt("q");
            pane.Refresh();
            Assert.True(pane.IsBusyTimerRunning);

            pane.Disconnect();
            Assert.False(pane.IsBusyTimerRunning);

            pane.Attach(false).GetAwaiter().GetResult();
            pane.Refresh();
            Assert.True(pane.IsBusyTimerRunning);
            pane.Dispose();
            Assert.False(pane.IsBusyTimerRunning);
        });
    }

    [Fact]
    public void Pane_ATurnWithNoOutputStillEndsAndReportsItsDuration()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();

            pane.Composer.Text = "a prompt with no answer";
            Assert.True(pane.HandleComposerKey(Key.Enter, ModifierKeys.None));
            Pump();

            Assert.NotNull(pane.LastTurnDuration);
            Assert.StartsWith("Answered in ", pane.StatusText);
            Assert.False(pane.IsStopEnabled);
        });
    }

    [Fact]
    public void EntryView_AssistantFooterShowsTheTurnDuration()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var started = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var answer = new AgentChatEntryView
            {
                Entry = new ChatEntry(Guid.NewGuid(), ChatRole.Assistant, ChatDelivery.None, "answer",
                    false, false, StartedAt: started, CompletedAt: started.AddSeconds(12))
            };
            Assert.Equal("Answered in 12 s", answer.FooterText);

            var step = new AgentChatEntryView
            {
                Entry = new ChatEntry(Guid.NewGuid(), ChatRole.Tool, ChatDelivery.None, "\u23FA dotnet test",
                    false, false, ChatToolStepState.Done, started, started.AddSeconds(2))
            };
            Assert.Equal("", step.FooterText);
        });
    }

    [Fact]
    public void Pane_PublishesTheCollapsedCardSummary()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            Assert.False(pane.Summary.HasContent);
            AgentCardTranscriptSummary? published = null;
            pane.SummaryChanged += summary => published = summary;

            source.Engine.NoteSentPrompt("q");
            source.Emit("line one\nline two\n");
            source.Emit("\u23FA dotnet test\n");
            pane.Refresh();

            Assert.Equal("line two", pane.Summary.LastLine);
            Assert.Equal(1, pane.Summary.StepCount);
            Assert.Equal(pane.Summary, published);
        });
    }

    [Fact]
    public void Pane_DraftSurvivesAHandoverWithoutDisposingTheSourcePane()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var cardId = Guid.NewGuid();
            AgentChatDraftStore.Clear(cardId);
            using var first = new AgentChatPane(new MockAgentSessionManager(), cardId,
                new MockAgentSessionManager().DefaultAgent, new FakeChatSource());
            first.Attach(false).GetAwaiter().GetResult();
            first.Composer.Text = "typed before a pop-out or a dock";

            // The source pane is still alive; a pop-out or dock creates a second pane for the
            // same card, and it must open with the text the user just typed.
            using var second = new AgentChatPane(new MockAgentSessionManager(), cardId,
                new MockAgentSessionManager().DefaultAgent, new FakeChatSource());
            Assert.Equal("typed before a pop-out or a dock", second.Composer.Text);
            AgentChatDraftStore.Clear(cardId);
        });
    }

    [Fact]
    public void Pane_LevelShortcutsSendAndStopWithoutComposerFocus()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();

            pane.Composer.Text = "from a focused row";
            Assert.True(pane.HandlePaneKey(Key.Enter, ModifierKeys.Control));
            Pump();
            Assert.Equal("from a focused row", source.LastSent);

            source.Engine.NoteSentPrompt("busy");
            pane.Refresh();
            Assert.True(pane.HandlePaneKey(Key.Escape, ModifierKeys.None));
            Pump();
            Assert.Equal(1, source.CancelCount);
        });
    }

    [Fact]
    public void Pane_SendFailureKeepsTheErrorMessageInTheStatus()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource { SendFailure = new System.IO.IOException("send failed") };
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();

            pane.Composer.Text = "will fail";
            Assert.True(pane.HandleComposerKey(Key.Enter, ModifierKeys.None));
            Pump();

            Assert.Equal("send failed", pane.StatusText);
        });
    }

    [Fact]
    public void Pane_SearchMatchesRespectTheRoleFilter()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            source.Engine.NoteSentPrompt("needle in the prompt");
            source.Emit("needle in the answer\n");
            pane.Refresh();

            pane.SelectRoleFilter("Assistant");
            pane.ToggleSearch();
            pane.SearchBox.Text = "needle";

            Assert.Equal(1, pane.SearchMatchCount);
            Assert.True(pane.StepSearch(1));
            Assert.Equal(ChatRole.Assistant, ((ChatEntry)pane.Transcript.SelectedItem!).Role);
        });
    }

    [Fact]
    public void Pane_EmptyStateShowsAHintUntilATranscriptEntry()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            Assert.Equal(Visibility.Visible, pane.EmptyState.Visibility);
            Assert.Contains("Ask ", pane.EmptyState.Text);
            Assert.Contains("Ctrl+Enter sends", pane.EmptyState.Text);
            Assert.Contains("Ctrl+Enter", pane.EmptyState.Text);
            Assert.Contains("Ctrl+Shift+C", pane.EmptyState.Text);
            Assert.Contains("Esc stops", pane.EmptyState.Text);

            pane.Attach(false).GetAwaiter().GetResult();
            source.Engine.NoteSentPrompt("hello");
            pane.Refresh();
            Assert.Equal(Visibility.Collapsed, pane.EmptyState.Visibility);
        });
    }

    [Fact]
    public void Pane_ShortcutsOpenSearchSendAndStopABusyTurn()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();

            Assert.True(pane.HandleComposerKey(Key.F, ModifierKeys.Control));
            Assert.True(pane.IsSearchOpen);
            Assert.True(pane.HandleComposerKey(Key.Escape, ModifierKeys.None));
            Assert.False(pane.IsSearchOpen);

            // Ctrl+Enter sends like Enter.
            pane.Composer.Text = "shortcut prompt";
            Assert.True(pane.HandleComposerKey(Key.Enter, ModifierKeys.Control));
            Pump();
            Assert.Equal("shortcut prompt", source.LastSent);

            // Escape stops a busy turn and asks the source to cancel.
            source.Engine.NoteSentPrompt("busy");
            pane.Refresh();
            Assert.True(pane.IsStopEnabled);
            Assert.True(pane.HandleComposerKey(Key.Escape, ModifierKeys.None));
            Pump();
            Assert.Equal(1, source.CancelCount);
        });
    }

    [Fact]
    public void Pane_SearchStepsThroughMatchesAndClearsItsHighlightOnClose()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            source.Engine.NoteSentPrompt("first");
            source.Emit("alpha answer\n");
            source.Engine.NoteSentPrompt("second");
            source.Emit("beta answer\n");
            pane.Refresh();

            pane.ToggleSearch();
            pane.SearchBox.Text = "answer";
            Assert.True(pane.StepSearch(1));
            Assert.NotNull(pane.Transcript.SelectedItem);
            Assert.True(pane.StepSearch(1));

            pane.CloseSearch();
            Assert.False(pane.IsSearchOpen);
            Assert.Null(pane.Transcript.SelectedItem);
        });
    }

    [Fact]
    public void Pane_RoleFilterHidesRowsWithoutRebuildingTheTranscript()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();
            source.Engine.NoteSentPrompt("q");
            source.Emit("answer\n");
            source.Emit("\u23FA dotnet test\n");
            pane.Refresh();
            int all = pane.Transcript.Items.Count;
            int entries = source.Engine.Snapshot().Count;
            Assert.True(all >= 3);

            pane.SelectRoleFilter("User");
            Assert.Single(pane.Transcript.Items.Cast<object>());
            // Hiding rows never removes them from the transcript state.
            Assert.Equal(entries, source.Engine.Snapshot().Count);

            pane.SelectRoleFilter("All");
            Assert.Equal(all, pane.Transcript.Items.Count);
        });
    }

    [Fact]
    public void Pane_ButtonsAreTabStopsInReadingOrder()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);

            Assert.True(pane.Composer.IsTabStop);
            Assert.True(pane.SendButton.Focusable && pane.SendButton.IsTabStop);
            Assert.True(pane.StopButton.Focusable && pane.StopButton.IsTabStop);
            Assert.True(pane.JumpButton.Focusable && pane.JumpButton.IsTabStop);
            Assert.True(pane.Composer.TabIndex < pane.SendButton.TabIndex);
            Assert.True(pane.SendButton.TabIndex < pane.StopButton.TabIndex);
            Assert.True(pane.StopButton.TabIndex < pane.JumpButton.TabIndex);
        });
    }

    [Fact]
    public void Pane_HistoryWalksSentPromptsAndKeepsTheUnsentDraft()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();

            pane.Composer.Text = "first prompt";
            Assert.True(pane.HandleComposerKey(Key.Enter, ModifierKeys.None));
            pane.Composer.Text = "second prompt";
            Assert.True(pane.HandleComposerKey(Key.Enter, ModifierKeys.None));
            Assert.Equal(["first prompt", "second prompt"], pane.History);

            pane.Composer.Text = "half typed draft";
            Assert.True(pane.HandleComposerKey(Key.Up, ModifierKeys.None));
            Assert.Equal("second prompt", pane.Composer.Text);
            Assert.True(pane.HandleComposerKey(Key.Up, ModifierKeys.None));
            Assert.Equal("first prompt", pane.Composer.Text);
            // An edit of a recalled prompt is not written back into the history.
            pane.Composer.Text = "first prompt edited";
            Assert.Equal(["first prompt", "second prompt"], pane.History);
            Assert.True(pane.HandleComposerKey(Key.Down, ModifierKeys.None));
            Assert.Equal("second prompt", pane.Composer.Text);
            Assert.True(pane.HandleComposerKey(Key.Down, ModifierKeys.None));
            Assert.Equal("half typed draft", pane.Composer.Text);
        });
    }

    [Fact]
    public void Pane_DraftSurvivesAPaneDisposeAndRecreate()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var cardId = Guid.NewGuid();
            AgentChatDraftStore.Clear(cardId);
            var source = new FakeChatSource();
            var pane = new AgentChatPane(new MockAgentSessionManager(), cardId,
                new MockAgentSessionManager().DefaultAgent, source);
            pane.Attach(false).GetAwaiter().GetResult();
            pane.Composer.Text = "unsent text pushed through the developer role";
            pane.Dispose();

            var reopenedSource = new FakeChatSource();
            using var reopened = new AgentChatPane(new MockAgentSessionManager(), cardId,
                new MockAgentSessionManager().DefaultAgent, reopenedSource);
            Assert.Equal("unsent text pushed through the developer role", reopened.Composer.Text);
            AgentChatDraftStore.Clear(cardId);
        });
    }

    [Fact]
    public void Pane_FileCompletionIsBoundedAndAcceptsAFile()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cwc-complete-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, "src"));
            System.IO.File.WriteAllText(System.IO.Path.Combine(root, "src", "App.cs"), "class App {}");
            System.IO.File.WriteAllText(System.IO.Path.Combine(root, "readme.md"), "notes");
            try
            {
                var source = new FakeChatSource();
                using var pane = CreatePane(source);
                pane.WorkingFolder = root;
                pane.Attach(false).GetAwaiter().GetResult();

                pane.Composer.Text = "explain @App";
                Assert.True(pane.IsCompletionOpen);
                Assert.Contains("src/App.cs", pane.CompletionItems);
                // Enter accepts the completion and never sends the partial prompt.
                Assert.True(pane.HandleComposerKey(Key.Enter, ModifierKeys.None));
                Assert.Null(source.LastSent);
                Assert.Contains("@src/App.cs ", pane.Composer.Text);
                Assert.False(pane.IsCompletionOpen);

                // Escape cancels a completion without sending.
                pane.Composer.Text = "read @re";
                Assert.True(pane.IsCompletionOpen);
                Assert.True(pane.HandleComposerKey(Key.Escape, ModifierKeys.None));
                Assert.False(pane.IsCompletionOpen);
                Assert.Equal("read @re", pane.Composer.Text);
            }
            finally
            {
                System.IO.Directory.Delete(root, recursive: true);
            }
        });
    }

    [Fact]
    public void Pane_RestoresVisibleSlashPaletteWhileLiveAttachIsStillRunning()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var cardId = Guid.NewGuid();
            var manager = new MockAgentSessionManager();
            var connected = new TaskCompletionSource();
            AgentChatDraftStore.Save(cardId, "/", []);
            try
            {
                var source = new FakeChatSource { AttachLifetime = connected.Task };
                using var pane = new AgentChatPane(manager, cardId, manager.DefaultAgent, source);
                var attach = pane.Attach(false);
                Pump();

                Assert.False(attach.IsCompleted);
                Assert.True(pane.Composer.IsEnabled);
                Assert.Equal(["/clear", "/stop", "/retry", "/fork", "/copy"], pane.CompletionItems);
                var palette = Assert.Single(LogicalDescendants(pane).OfType<ListBox>(),
                    list => !ReferenceEquals(list, pane.Transcript));
                Assert.Equal(Visibility.Visible, ((Border)LogicalTreeHelper.GetParent(palette)).Visibility);

                Assert.True(pane.HandleComposerKey(Key.Escape, ModifierKeys.None));
                Assert.Equal(Visibility.Collapsed, ((Border)LogicalTreeHelper.GetParent(palette)).Visibility);
                connected.SetResult();
                Pump();
            }
            finally
            {
                AgentChatDraftStore.Clear(cardId);
            }
        });
    }

    [Fact]
    public void Pane_SlashPaletteRunsAnExistingActionAndSendsUnknownTextLiterally()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Attach(false).GetAwaiter().GetResult();

            pane.Composer.Text = "/cl";
            Assert.True(pane.IsCompletionOpen);
            Assert.Equal(["/clear"], pane.CompletionItems);
            pane.AcceptCompletion();
            Assert.Equal(1, source.ClearCount);
            Assert.Equal("", pane.Composer.Text);

            // A slash word that matches nothing is an ordinary prompt.
            pane.Composer.Text = "/notacommand";
            Assert.False(pane.IsCompletionOpen);
            Assert.True(pane.HandleComposerKey(Key.Enter, ModifierKeys.None));
            Assert.Equal("/notacommand", source.LastSent);
        });
    }

    [Fact]
    public void Pane_AttachmentAppendsThePathAsContext()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            pane.Composer.Text = "look at this";

            pane.AttachFile(@"C:\work\Program.cs");

            Assert.Contains("look at this", pane.Composer.Text);
            Assert.Contains("Attached file: C:\\work\\Program.cs", pane.Composer.Text);
        });
    }

    [Fact]
    public void Pane_SizeHintAppearsNearThePromptLimit()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            Assert.Equal(Visibility.Collapsed, pane.SizeHint.Visibility);

            pane.Composer.Text = new string('x', 8_100);

            Assert.Equal(Visibility.Visible, pane.SizeHint.Visibility);
            Assert.Contains("8100 / 10000", pane.SizeHint.Text);
        });
    }

    [Fact]
    public void Pane_ComposerGrowsToFortyPercentOfThePaneHeight()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var source = new FakeChatSource();
            using var pane = CreatePane(source);
            var host = new Border { Width = 400, Height = 600, Child = pane };
            host.Measure(new Size(400, 600));
            host.Arrange(new Rect(0, 0, 400, 600));
            pane.UpdateLayout();

            Assert.Equal(240, pane.ComposerMaxHeight, 3);
        });
    }

    private static string DocumentText(System.Windows.Controls.RichTextBox host) =>
        new System.Windows.Documents.TextRange(host.Document.ContentStart, host.Document.ContentEnd).Text;

    private static string DescendantText(DependencyObject root)
    {
        var text = new System.Text.StringBuilder();
        Append(root);
        return text.ToString();

        void Append(DependencyObject node)
        {
            switch (node)
            {
                case TextBlock block:
                    text.Append(block.Text).Append('\n');
                    break;
                case System.Windows.Controls.RichTextBox host:
                    text.Append(new System.Windows.Documents.TextRange(
                        host.Document.ContentStart, host.Document.ContentEnd).Text).Append('\n');
                    break;
            }
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) Append(child);
        }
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

    [Fact]
    public void Pane_DraftHandoverPopOutKeepsOverlayDraftAfterDockedDispose()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var manager = new MockAgentSessionManager();
            var profile = manager.DefaultAgent;
            var cardId = Guid.NewGuid();
            AgentChatDraftStore.Clear(cardId);
            var sourceA = new FakeChatSource();
            using var docked = new AgentChatPane(manager, cardId, profile, sourceA);
            docked.Attach(false).GetAwaiter().GetResult();
            docked.Composer.Text = "A";
            Pump();
            docked.RetireDraftOwnership();

            var sourceB = new FakeChatSource();
            using var overlay = new AgentChatPane(manager, cardId, profile, sourceB);
            overlay.ReloadDraftFromStore();
            Pump();
            Assert.Equal("A", overlay.Composer.Text);

            overlay.Composer.Text = "B";
            Pump();
            overlay.SaveDraft();

            docked.Dispose();
            Pump();

            Assert.Equal("B", overlay.Composer.Text);
            Assert.Equal("B", AgentChatDraftStore.Get(cardId)?.Text);
        });
    }

    [Fact]
    public void Pane_DraftHandoverDockedReloadsNewestOverlayDraft()
    {
        WorkspaceViewTests.OnSta(() =>
        {
            var manager = new MockAgentSessionManager();
            var profile = manager.DefaultAgent;
            var cardId = Guid.NewGuid();
            AgentChatDraftStore.Clear(cardId);
            var sourceOverlay = new FakeChatSource();
            using var overlay = new AgentChatPane(manager, cardId, profile, sourceOverlay);
            overlay.Attach(false).GetAwaiter().GetResult();
            overlay.Composer.Text = "A";
            Pump();
            overlay.SaveDraft();

            var sourceDocked = new FakeChatSource();
            using var docked = new AgentChatPane(manager, cardId, profile, sourceDocked);
            docked.ReloadDraftFromStore();
            Pump();
            Assert.Equal("A", docked.Composer.Text);

            docked.Composer.Text = "B";
            Pump();
            docked.SaveDraft();

            overlay.ReloadDraftFromStore();
            Pump();
            Assert.Equal("B", overlay.Composer.Text);
        });
    }

    private sealed class FakeChatSource : IChatTranscriptSource
    {
        private readonly List<bool> _attachModes = [];
        public ChatTranscriptEngine Engine { get; } = new();
        public event Action? Changed;
        public event Action<string>? StatusChanged { add { } remove { } }
        public bool IsAttached { get; private set; }
        public bool IsObserving { get; private set; }
        public string? LastSent { get; private set; }
        public int SendCount { get; private set; }
        public int CancelCount { get; private set; }
        public int ClearCount { get; private set; }
        public bool Disposed { get; private set; }
        public Exception? AttachFailure { get; init; }
        public Task? AttachLifetime { get; init; }
        public Exception? SendFailure { get; init; }
        public IReadOnlyList<bool> AttachModes => _attachModes;

        public Task Attach(bool observe, CancellationToken cancellation = default)
        {
            if (AttachFailure != null) throw AttachFailure;
            IsObserving = observe;
            _attachModes.Add(observe);
            IsAttached = true;
            Changed?.Invoke();
            return AttachLifetime ?? Task.CompletedTask;
        }

        public Task SendAsync(string text, CancellationToken cancellation = default)
        {
            if (SendFailure != null) throw SendFailure;
            LastSent = text;
            SendCount++;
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

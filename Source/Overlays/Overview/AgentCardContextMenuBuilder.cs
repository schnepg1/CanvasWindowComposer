using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Overlays;

/// <summary>
/// Builds the in-place context menu for living agent cards on the canvas.
/// </summary>
internal static class AgentCardContextMenuBuilder
{
    public static ContextMenuStrip Build(
        CanvasAnnotation note,
        bool isLive,
        Action<AgentProfile> onSelectProfile,
        Action onToggleAgent,
        Action onSetWorkingDirectory,
        Action onEditPrompt,
        Action onToggleLiveConsole,
        Action onPutInBackpack,
        Action onDeleteAgentCard,
        Action? onToggleExpandCollapse = null,
        Action? onInspect = null,
        Action? onSaveAsTemplate = null,
        IReadOnlyList<AgentTemplate>? templates = null,
        Action<AgentTemplate>? onCreateFromTemplate = null,
        Action? onRename = null,
        Action? onToggleOutput = null,
        Action<int>? onCardSizeStep = null,
        Action<int>? onTerminalTextStep = null,
        Action<int>? onChatTextStep = null,
        bool? showResizeHandles = null,
        Action? onToggleResizeHandles = null,
        AgentConsoleMode consoleMode = AgentConsoleMode.Terminal,
        Action<AgentConsoleMode>? onSetConsoleMode = null,
        string? conversationFolder = null,
        Action<string?>? onOpenConversation = null,
        Action? onProjectHistory = null,
        Action? onSendWorkerHome = null)
    {
        var menu = new ContextMenuStrip();
        var activeProfile = HerdrSessions.FindAgent(note.AgentRole);

        // 1. Agent Profile with 5 profile submenu items
        var profileMenu = new ToolStripMenuItem("Agent Profile");
        foreach (var agent in HerdrSessions.SupportedAgents)
        {
            string displayName = agent.Id switch
            {
                "codex" => "OpenAI Codex",
                "gemini" => "Google Gemini CLI",
                _ => agent.DisplayName
            };
            var item = new ToolStripMenuItem(displayName)
            {
                Checked = string.Equals(agent.Id, activeProfile.Id, StringComparison.OrdinalIgnoreCase)
            };
            var targetAgent = agent;
            item.Click += (_, _) => onSelectProfile(targetAgent);
            profileMenu.DropDownItems.Add(item);
        }
        menu.Items.Add(profileMenu);
        if (onRename != null)
        {
            var rename = new ToolStripMenuItem("Rename Agent…");
            rename.Click += (_, _) => onRename();
            menu.Items.Add(rename);
        }

        // 2. Start Agent / Stop Agent (toggles based on whether the agent session is currently live)
        var toggleAgent = new ToolStripMenuItem(isLive ? "Stop Agent" : "Start Agent");
        toggleAgent.Click += (_, _) => onToggleAgent();
        menu.Items.Add(toggleAgent);
        if (onOpenConversation != null && conversationFolder != null && AgentConversationStore.Supports(activeProfile.Id))
        {
            var history = new ToolStripMenuItem("Chat history");
            menu.Items.Add(history);
            if (onProjectHistory != null)
            {
                var browse = new ToolStripMenuItem("Project history…");
                browse.Click += (_, _) => onProjectHistory();
                history.DropDownItems.Add(browse);
            }
            if (isLive)
                history.DropDownItems.Add(new ToolStripMenuItem("Stop Agent to switch conversations") { Enabled = false });
            else
            {
                var start = new ToolStripMenuItem("New chat");
                start.Click += (_, _) => onOpenConversation(null);
                history.DropDownItems.Add(start);
                history.DropDownItems.Add(new ToolStripSeparator());
            }
            var status = new ToolStripMenuItem("Loading conversations…") { Enabled = false };
            history.DropDownItems.Add(status);
            menu.Opened += LoadHistory;
            async void LoadHistory(object? sender, EventArgs args)
            {
                menu.Opened -= LoadHistory;
                using var lifetime = new CancellationTokenSource();
                void Cancel(object? sender, EventArgs args) => lifetime.Cancel();
                menu.Disposed += Cancel;
                menu.Closed += Cancel;
                try
                {
                    var owner = new HistoryCard(note.Id, new MissionAgentCard(note).Name, activeProfile.Id);
                    var entries = await new ProjectHistoryStore().SearchAsync(conversationFolder, [owner], "", false, lifetime.Token);
                    if (lifetime.IsCancellationRequested || history.IsDisposed) return;
                    if (entries is HistoryResults { IsPartial: true }) status.Text = "Some history could not be read";
                    else if (entries.Count == 0) status.Text = "No saved conversations in this folder";
                    else
                    {
                        history.DropDownItems.Remove(status);
                        status.Dispose();
                    }
                    if (entries.Count > 0)
                    {
                        AddConversationItems(history, entries.Select(e => e.Pinned
                            ? e.Conversation with { Title = "★ " + e.Conversation.Title }
                            : e.Conversation).ToArray(), isLive, onOpenConversation);
                    }
                }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
                    or System.Text.Json.JsonException or NotSupportedException)
                {
                    if (!lifetime.IsCancellationRequested && !status.IsDisposed) status.Text = "Could not read conversation history";
                }
                finally
                {
                    menu.Disposed -= Cancel;
                    menu.Closed -= Cancel;
                }
            }
        }
        if (onToggleOutput != null && activeProfile.Id == "codex")
        {
            var output = new ToolStripMenuItem("Show completed answers on canvas (restart agent to apply)") { Checked = note.WantsAgentOutput };
            output.Click += (_, _) => onToggleOutput();
            menu.Items.Add(output);
        }
        if (onInspect != null)
        {
            var inspect = new ToolStripMenuItem("Inspect Agent");
            inspect.Click += (_, _) => onInspect();
            menu.Items.Add(inspect);
        }

        // 3. Set Working Directory…
        var setWorkingDir = new ToolStripMenuItem("Set Working Directory…");
        setWorkingDir.Click += (_, _) => onSetWorkingDirectory();
        menu.Items.Add(setWorkingDir);

        // 4. Edit Prompt…
        var editPrompt = new ToolStripMenuItem("Edit Prompt…");
        editPrompt.Click += (_, _) => onEditPrompt();
        menu.Items.Add(editPrompt);

        // 5. Toggle In-Canvas Console / Watch Terminal
        string consoleLabel = isLive
            ? consoleMode == AgentConsoleMode.Chat ? "Watch Chat" : "Watch Terminal"
            : "Toggle Live Console";
        var toggleConsole = new ToolStripMenuItem(consoleLabel);
        toggleConsole.AccessibleName = "Toggle In-Canvas Console";
        toggleConsole.Click += (_, _) => onToggleLiveConsole();
        menu.Items.Add(toggleConsole);

        if (onSetConsoleMode != null)
        {
            var viewMenu = new ToolStripMenuItem($"Console view: {(consoleMode == AgentConsoleMode.Chat ? "Chat" : "Terminal")}");
            var terminalItem = new ToolStripMenuItem("Terminal console")
            {
                Checked = consoleMode == AgentConsoleMode.Terminal
            };
            terminalItem.Click += (_, _) => onSetConsoleMode(AgentConsoleMode.Terminal);
            viewMenu.DropDownItems.Add(terminalItem);
            var chatItem = new ToolStripMenuItem("Chat transcript")
            {
                Checked = consoleMode == AgentConsoleMode.Chat
            };
            chatItem.Click += (_, _) => onSetConsoleMode(AgentConsoleMode.Chat);
            viewMenu.DropDownItems.Add(chatItem);
            menu.Items.Add(viewMenu);
        }

        // 6. Expand to Full Card / Collapse to Satellite Pill
        if (note.Bounds.Height <= 60)
        {
            var expandItem = new ToolStripMenuItem("Expand to Full Card");
            expandItem.Click += (_, _) => onToggleExpandCollapse?.Invoke();
            menu.Items.Add(expandItem);
        }
        else
        {
            var collapseItem = new ToolStripMenuItem("Collapse to Satellite Pill");
            collapseItem.Click += (_, _) => onToggleExpandCollapse?.Invoke();
            menu.Items.Add(collapseItem);
        }

        // 7. Agent card size and terminal text size, each adjustable on its own
        if (onCardSizeStep != null)
        {
            var sizeMenu = new ToolStripMenuItem($"Card size: {Math.Round(AgentCardScale.CardScale * 100)}%");
            AddSizeItem(sizeMenu, "Bigger card (+25%)", 1, onCardSizeStep);
            AddSizeItem(sizeMenu, "Smaller card (-25%)", -1, onCardSizeStep);
            AddSizeItem(sizeMenu, "Reset card size", 0, onCardSizeStep);
            menu.Items.Add(sizeMenu);
        }
        if (onTerminalTextStep != null)
        {
            var terminalMenu = new ToolStripMenuItem($"Terminal text: {AgentCardScale.TerminalFontSize:0.#} pt");
            AddSizeItem(terminalMenu, "Bigger terminal text (+25%)", 1, onTerminalTextStep);
            AddSizeItem(terminalMenu, "Smaller terminal text (-25%)", -1, onTerminalTextStep);
            AddSizeItem(terminalMenu, "Reset terminal text", 0, onTerminalTextStep);
            menu.Items.Add(terminalMenu);
        }
        if (onChatTextStep != null)
        {
            // Chat text is its own setting: the two sizes never move each other.
            var chatMenu = new ToolStripMenuItem($"Chat text: {AgentCardScale.ChatFontSize:0.#} pt");
            AddSizeItem(chatMenu, "Bigger chat text (+1 pt)", 1, onChatTextStep);
            AddSizeItem(chatMenu, "Smaller chat text (-1 pt)", -1, onChatTextStep);
            AddSizeItem(chatMenu, "Reset chat text", 0, onChatTextStep);
            menu.Items.Add(chatMenu);
        }

        // 8. Corner handles for a manual resize, like text cards show
        if (onToggleResizeHandles != null)
        {
            var handles = new ToolStripMenuItem("Resize handles")
            {
                Checked = showResizeHandles ?? AgentCardScale.ShowResizeHandles
            };
            handles.Click += (_, _) => onToggleResizeHandles();
            menu.Items.Add(handles);
        }

        // Separator
        menu.Items.Add(new ToolStripSeparator());

        if (onSaveAsTemplate != null)
        {
            var saveTemplate = new ToolStripMenuItem("Save as Agent Template…");
            saveTemplate.Click += (_, _) => onSaveAsTemplate();
            menu.Items.Add(saveTemplate);
        }

        if (onCreateFromTemplate != null)
        {
            var newFromTemplate = new ToolStripMenuItem("Apply Template");
            if (templates is { Count: > 0 })
            {
                foreach (var template in templates)
                {
                    var captured = template;
                    var templateItem = new ToolStripMenuItem(template.Name);
                    templateItem.Click += (_, _) => onCreateFromTemplate(captured);
                    newFromTemplate.DropDownItems.Add(templateItem);
                }
            }
            else
            {
                newFromTemplate.DropDownItems.Add(new ToolStripMenuItem("(No saved templates)") { Enabled = false });
            }
            menu.Items.Add(newFromTemplate);
        }

        if (onSaveAsTemplate != null || onCreateFromTemplate != null)
        {
            menu.Items.Add(new ToolStripSeparator());
        }

        // Put in backpack
        var putInBackpack = new ToolStripMenuItem("Put in backpack");
        putInBackpack.Click += (_, _) => onPutInBackpack();
        menu.Items.Add(putInBackpack);

        // Send worker home: stop the session and optionally clean its linked worktree/branch.
        // All safety planning/execution lives in the headless WorkerHomeService; this only raises the owner flow.
        if (onSendWorkerHome != null)
        {
            var sendWorkerHome = new ToolStripMenuItem("Send worker home…");
            sendWorkerHome.Click += (_, _) => onSendWorkerHome();
            menu.Items.Add(sendWorkerHome);
        }

        // Delete agent card
        var deleteCard = new ToolStripMenuItem("Delete agent card");
        deleteCard.Click += (_, _) => onDeleteAgentCard();
        menu.Items.Add(deleteCard);

        return menu;
    }

    internal static void AddConversationItems(ToolStripMenuItem history, IReadOnlyList<AgentConversation> entries,
        bool isLive, Action<string?> open, int offset = 0)
    {
        const int pageSize = 25;
        int end = Math.Min(entries.Count, offset + pageSize);
        for (int index = offset; index < end; index++)
        {
            var entry = entries[index];
            var title = entry.Title.ReplaceLineEndings(" ").Replace('\t', ' ').Trim();
            if (title.Length == 0) title = "Untitled chat";
            if (title.Length > 60) title = title[..59] + "…";
            var item = new ToolStripMenuItem($"{entry.UpdatedAt.ToLocalTime():g}   {title.Replace("&", "&&")}")
            {
                Enabled = !isLive,
                ToolTipText = $"Resume {entry.SessionId}"
            };
            if (!isLive) item.Click += (_, _) => open(entry.SessionId);
            history.DropDownItems.Add(item);
        }
        if (end == entries.Count) return;
        var older = new ToolStripMenuItem("Older conversations");
        older.DropDownItems.Add("Loading…");
        older.DropDownOpening += LoadOlder;
        history.DropDownItems.Add(older);
        void LoadOlder(object? sender, EventArgs args)
        {
            older.DropDownOpening -= LoadOlder;
            older.DropDownItems[0].Dispose();
            AddConversationItems(older, entries, isLive, open, end);
        }
    }

    private static void AddSizeItem(ToolStripMenuItem parent, string text, int steps, Action<int> apply)
    {
        var item = new ToolStripMenuItem(text);
        item.Click += (_, _) => apply(steps);
        parent.DropDownItems.Add(item);
    }
}

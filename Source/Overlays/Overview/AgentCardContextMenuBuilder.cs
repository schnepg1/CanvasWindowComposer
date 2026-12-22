using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
        Action<AgentConsoleMode>? onSetConsoleMode = null)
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
            var newFromTemplate = new ToolStripMenuItem("New Card from Template");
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

        // Delete agent card
        var deleteCard = new ToolStripMenuItem("Delete agent card");
        deleteCard.Click += (_, _) => onDeleteAgentCard();
        menu.Items.Add(deleteCard);

        return menu;
    }

    private static void AddSizeItem(ToolStripMenuItem parent, string text, int steps, Action<int> apply)
    {
        var item = new ToolStripMenuItem(text);
        item.Click += (_, _) => apply(steps);
        parent.DropDownItems.Add(item);
    }
}

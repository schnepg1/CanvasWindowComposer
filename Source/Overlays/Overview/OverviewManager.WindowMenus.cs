using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CanvasDesktop.Overlays;

// Window menu routing and ownership.
internal sealed partial class OverviewManager
{
    private WorkspaceContextMenu? _windowContextMenu;
    private ContextMenuStrip? _activeCardMenu;
    private ContextMenuStrip? _interactionMenu;
    private ContextMenuStrip? _annotationContextMenu;
    internal ContextMenuStrip? AnnotationContextMenu => _annotationContextMenu;

    private bool TryShowWindowContextMenu(OverviewOverlay pass, Point location)
    {
        var (wx, wy) = _camera.WorldFromVirtual(location.X + pass.OriginX, location.Y + pass.OriginY);
        int hit = HitOverviewWindow(pass, location.X, location.Y, wx, wy);
        if (hit < 0) return false;
        // Resolving a workspace entry can refresh/reorder the overview. Retain
        // the clicked HWND before publishing workspace changes.
        var window = _windows.Windows[hit].HWnd;
        if (Control.FromHandle(window) is PlaceholderForm card)
        {
            _activeCardMenu = card.ContextMenuStrip; // Borrowed; the card owns disposal.
            if (_activeCardMenu != null)
            {
                AddWindowPeekCommand(_activeCardMenu, pass, window, borrowed: true);
                AddMainPlaceholderFlight(_activeCardMenu, pass, window);
                ShowCanvasContextMenu(_activeCardMenu, pass, location);
            }
        }
        else if (_placeholderWorkspace?.GetWindowContextItem(window) is { } id)
        {
            _windowContextMenu?.Dispose();
            _windowContextMenu = new WorkspaceContextMenu(_placeholderWorkspace, id, ExportWorkflowFromWindow);
            AddWindowInteractionCommand(_windowContextMenu, pass, window);
            AddWindowPeekCommand(_windowContextMenu, pass, window);
            ShowCanvasContextMenu(_windowContextMenu, pass, location);
        }
        else ShowWindowInteractionMenu(pass, window, location);
        return true;
    }

    private void AddMainPlaceholderFlight(ContextMenuStrip menu, OverviewOverlay pass, IntPtr window)
    {
        if (_placeholderWorkspace?.ResolveMainNavigationWindow(window) is not { } main || main == window) return;
        var fly = new ToolStripMenuItem("Fly to main placeholder");
        fly.Click += (_, _) => pass.BeginInvoke(() => NavigateToWindow(window));
        menu.Items.Insert(0, fly);
        menu.Closed += Remove;

        void Remove(object? sender, ToolStripDropDownClosedEventArgs args)
        {
            menu.Closed -= Remove;
            menu.Items.Remove(fly);
            fly.Dispose();
        }
    }

    private void ExportWorkflowFromWindow(Guid windowId)
    {
        ExportCurrentWorkflowToClipboard(windowId);
    }

    internal void AddWindowInteractionCommand(ContextMenuStrip menu, OverviewOverlay pass, IntPtr window)
    {
        // Saved live windows also use WorkspaceContextMenu. Do not let that
        // branch hide the interaction action; placeholders/cached cards cannot forward input.
        if (!CanInteract(pass, window)) return;
        var interact = new ToolStripMenuItem("Interact with window (mouse and keyboard)");
        interact.Click += (_, _) => pass.BeginInvoke(() =>
        {
            if (!_disposed && CurrentMode == OverviewMode.Zooming) BeginWindowInteraction(pass, window);
        });
        menu.Items.Insert(0, interact);
        menu.Items.Insert(1, new ToolStripSeparator());
    }

    private void ShowWindowInteractionMenu(OverviewOverlay pass, IntPtr window, Point location)
    {
        _interactionMenu?.Dispose();
        var menu = _interactionMenu = new ContextMenuStrip();
        var interact = menu.Items.Add("Interact with window (mouse and keyboard)");
        interact.Enabled = CanInteract(pass, window);
        interact.Click += (_, _) => pass.BeginInvoke(() =>
        {
            if (!_disposed && CurrentMode == OverviewMode.Zooming) BeginWindowInteraction(pass, window);
        });
        menu.Items.Add("Open window at desktop size", null, (_, _) =>
        {
            foreach (var entry in _windows.Windows)
                if (entry.HWnd == window) { GoToWindow(window, entry.World); break; }
        });
        AddWindowPeekCommand(menu, pass, window);
        ShowCanvasContextMenu(menu, pass, location);
    }

    private static void ShowCanvasContextMenu(ContextMenuStrip menu, OverviewOverlay pass, Point location)
    {
        HWND owner = (HWND)pass.Handle;
        if (PInvoke.GetForegroundWindow() != owner)
            PInvoke.SetForegroundWindow(owner);
        CanvasZOrder.RegisterPriorityMenu(menu);
        menu.Show(pass, location);
    }

    internal void AddWindowPeekCommand(ContextMenuStrip menu, OverviewOverlay pass, IntPtr window, bool borrowed = false)
    {
        if (!_appConfig.EnableCanvasPeek || !TryResolvePeekSource(window, out _, out _)) return;
        var peek = new ToolStripMenuItem("Preview window (Canvas Peek)");
        peek.Click += (_, _) => pass.BeginInvoke(() =>
        {
            if (!_disposed && CurrentMode == OverviewMode.Zooming) ShowWindowPeek(pass, window);
        });
        menu.Items.Insert(0, peek);
        if (borrowed)
        {
            void Remove(object? sender, ToolStripDropDownClosedEventArgs args)
            {
                menu.Closed -= Remove;
                menu.Items.Remove(peek);
                peek.Dispose();
            }
            menu.Closed += Remove;
        }
    }

    public bool CloseActiveMenus()
    {
        bool hadMenu = false;
        if (_activeCardMenu != null && _activeCardMenu.Visible)
        {
            _activeCardMenu.Close();
            _activeCardMenu = null;
            hadMenu = true;
        }
        if (_windowContextMenu != null && _windowContextMenu.Visible)
        {
            _windowContextMenu.Close();
            _windowContextMenu = null;
            hadMenu = true;
        }
        if (_interactionMenu != null && _interactionMenu.Visible)
        {
            _interactionMenu.Close();
            _interactionMenu = null;
            hadMenu = true;
        }
        if (_annotationContextMenu != null && _annotationContextMenu.Visible)
        {
            _annotationContextMenu.Close();
            _annotationContextMenu = null;
            hadMenu = true;
        }
        if (_unifiedDock?.Panel.HasOpenDropDown == true)
        {
            _unifiedDock.Panel.CloseDropDowns();
            hadMenu = true;
        }
        return hadMenu;
    }

    internal bool TryShowAnnotationContextMenu(OverviewOverlay pass, Point location)
    {
        var pointer = Pointer(pass, new MouseEventArgs(MouseButtons.Right, 1, location.X, location.Y, 0));
        if (_annotationDocument != null && _annotationTool != null)
        {
            var note = _annotationDocument.Items.LastOrDefault(a => a.DesktopId == _annotationDesktop()
                && !a.InInventory && !HiddenByPlugDocking(a) && a.Kind == CanvasDesktop.CanvasView.AnnotationKind.Text
                && CanvasDesktop.CanvasView.AnnotationGeometry.Hit(a, pointer.World, pointer.View));
            if (note != null)
            {
                _annotationContextMenu?.Dispose();
                ContextMenuStrip menu;

                if (MissionAgentCard.IsCard(note))
                {
                    var card = new MissionAgentCard(note);
                    bool isLive = IsAgentSessionLive(card.Id);
                    var conversationFolder = ResolveCardFolder(card);
                    menu = _annotationContextMenu = AgentCardContextMenuBuilder.Build(
                        note,
                        isLive,
                        agent => pass.BeginInvoke(() => SetAgentProfile(note.Id, agent.Id)),
                        () => pass.BeginInvoke(() =>
                        {
                            if (!_disposed)
                            {
                                if (isLive) StopAgentSession(card);
                                else StartAgentSession(card);
                            }
                        }),
                        () => pass.BeginInvoke(() => { if (!_disposed) PromptChangeWorkingFolder(card); }),
                        () => pass.BeginInvoke(() => { if (!_disposed) PromptEditPrompt(card); }),
                        () => pass.BeginInvoke(() =>
                        {
                            if (!_disposed)
                            {
                                var current = _annotationDocument?.Items.FirstOrDefault(i => i.Id == note.Id);
                                double height = current != null ? Math.Abs(current.B.Y - current.A.Y) : note.Bounds.Height;
                                if (isLive && height >= 180)
                                {
                                    FocusAgentTerminalOverlay(note.Id);
                                }
                                else
                                {
                                    ToggleAgentConsoleDrawer(note.Id);
                                }
                            }
                        }),
                        () => pass.BeginInvoke(() =>
                        {
                            if (!_disposed)
                            {
                                CloseAgentTerminalOverlay(note.Id);
                                CollectNoteInInventory(note.Id);
                            }
                        }),
                        () => pass.BeginInvoke(() =>
                        {
                            if (!_disposed)
                            {
                                DeleteAgentCard(note.Id);
                            }
                        }),
                        onToggleExpandCollapse: () => pass.BeginInvoke(() => { if (!_disposed) ToggleAgentCardSize(note.Id); }),
                        onInspect: () => pass.BeginInvoke(() => ShowMissionAgent(card)),
                        onRename: () => pass.BeginInvoke(() => PromptRenameAgentCard(note.Id, CanvasPanelOwner)),
                        onToggleOutput: () => pass.BeginInvoke(() => ToggleCodexOutput(note.Id)),
                        onSaveAsTemplate: () => pass.BeginInvoke(() => { if (!_disposed) PromptSaveAsTemplate(card); }),
                        templates: AgentTemplates.Templates,
                        onCreateFromTemplate: template => pass.BeginInvoke(() =>
                        {
                            if (!_disposed)
                            {
                                string? taskId = string.IsNullOrWhiteSpace(note.AgentTaskId) ? null : note.AgentTaskId;
                                CreateAgentCardFromTemplate(template, new CanvasDesktop.CanvasView.CanvasPoint(note.Bounds.Right + 24, note.Bounds.Y), taskId);
                            }
                        }),
                        onCardSizeStep: step => pass.BeginInvoke(() =>
                        {
                            if (!_disposed) AdjustAgentCardSize(step, note.Id);
                        }),
                        onTerminalTextStep: step => pass.BeginInvoke(() =>
                        {
                            if (!_disposed) AdjustAgentTerminalTextSize(step);
                        }),
                        onChatTextStep: step => pass.BeginInvoke(() =>
                        {
                            if (!_disposed) AdjustAgentChatTextSize(step);
                        }),
                        showResizeHandles: AgentCardScale.ShowResizeHandles,
                        onToggleResizeHandles: () => pass.BeginInvoke(() =>
                        {
                            if (!_disposed) ToggleAgentCardResizeHandles();
                        }),
                        consoleMode: note.AgentConsoleMode,
                        onSetConsoleMode: mode => pass.BeginInvoke(() =>
                        {
                            if (!_disposed) SetAgentConsoleMode(note.Id, mode);
                        }),
                        conversationFolder: conversationFolder,
                        onOpenConversation: id => pass.BeginInvoke(() =>
                        {
                            if (!_disposed) _ = OpenAgentConversationAsync(note, conversationFolder, id);
                        }),
                        onProjectHistory: () => pass.BeginInvoke(() =>
                        {
                            if (!_disposed && conversationFolder != null) ShowProjectHistory(note, conversationFolder);
                        }));
                }
                else
                {
                    menu = _annotationContextMenu = new ContextMenuStrip();
                    if (note.AgentOutputFullCardId != null && note.AgentOutputFullKey != null)
                    {
                        var fullAnswer = new ToolStripMenuItem("Open full answer…");
                        fullAnswer.Click += (_, _) => pass.BeginInvoke(() => ShowFullCodexOutput(note.Id));
                        menu.Items.Add(fullAnswer);
                    }
                    var putInBackpack = new ToolStripMenuItem("Put in backpack");
                    putInBackpack.Click += (_, _) => pass.BeginInvoke(() =>
                    {
                        if (!_disposed) CollectNoteInInventory(note.Id);
                    });
                    menu.Items.Add(putInBackpack);

                    menu.Items.Add(new ToolStripSeparator());

                    var editNote = new ToolStripMenuItem("Edit note…");
                    editNote.Click += (_, _) => pass.BeginInvoke(() =>
                    {
                        if (!_disposed)
                        {
                            _annotationTool.Select(note.Id);
                            QueueAnnotationTextEdit(note, new Point(location.X + pass.OriginX, location.Y + pass.OriginY));
                        }
                    });
                    menu.Items.Add(editNote);

                    var cutNote = new ToolStripMenuItem("Cut note");
                    cutNote.Click += (_, _) => pass.BeginInvoke(() =>
                    {
                        if (!_disposed)
                        {
                            _annotationTool.Select(note.Id);
                            CutSelectedAnnotations();
                        }
                    });
                    menu.Items.Add(cutNote);

                    var copyNote = new ToolStripMenuItem("Copy note");
                    copyNote.Click += (_, _) => pass.BeginInvoke(() =>
                    {
                        if (!_disposed)
                        {
                            _annotationTool.Select(note.Id);
                            CopySelectedAnnotations();
                        }
                    });
                    menu.Items.Add(copyNote);

                    var deleteNote = new ToolStripMenuItem("Delete note");
                    deleteNote.Click += (_, _) => pass.BeginInvoke(() =>
                    {
                        if (!_disposed)
                        {
                            _annotationDocument.Delete(note.DesktopId, note.Id);
                            SpawnDissolution([note]);
                            _annotationStore?.Save();
                            Selection.Clear();
                            ReconcileVisuals();
                        }
                    });
                    menu.Items.Add(deleteNote);
                }

                ShowCanvasContextMenu(menu, pass, location);
                return true;
            }
        }

        if (_zones != null)
        {
            var zone = _zones.Items.LastOrDefault(z => !z.IsTemporaryArea && !z.IsMission
                && ZoneLabelLayout.Get(z.Bounds, pointer.View) is { } label
                && label.Contains(pointer.Position.X, pointer.Position.Y));
            if (zone != null)
            {
                _annotationContextMenu?.Dispose();
                var menu = _annotationContextMenu = new ContextMenuStrip();
                AddProjectFolderItems(menu, zone, () => pass.BeginInvoke(() =>
                {
                    if (!_disposed) ChooseProjectFolder(pass, zone.Id);
                }));

                var putProjectInBackpack = new ToolStripMenuItem("Put in backpack");
                putProjectInBackpack.Click += (_, _) => pass.BeginInvoke(() =>
                {
                    if (!_disposed) CollectProjectInInventory(zone.Id);
                });
                menu.Items.Add(putProjectInBackpack);

                var deleteArea = new ToolStripMenuItem("Delete area…");
                deleteArea.Click += (_, _) => pass.BeginInvoke(() =>
                {
                    if (!_disposed) DeleteProjectZone(pass, zone.Id);
                });
                menu.Items.Add(deleteArea);

                ShowCanvasContextMenu(menu, pass, location);
                return true;
            }
        }

        return false;
    }

    private const int ProjectFolderMenuTextLimit = 72;

    // The project menu reports the folder it already manages, then offers to replace it.
    internal static void AddProjectFolderItems(ContextMenuStrip menu, ZoneView zone, Action chooseFolder)
    {
        string? path = zone.ProjectFolderPath;
        bool assigned = !string.IsNullOrWhiteSpace(path);
        if (assigned)
        {
            menu.Items.Add(new ToolStripMenuItem($"Folder: {FitProjectFolderMenuText(path!)}")
            {
                Enabled = false,
                ToolTipText = path
            });
        }
        var action = new ToolStripMenuItem(assigned ? "Change project folder…" : "Choose project folder…")
        {
            ToolTipText = assigned ? path : string.Empty
        };
        action.Click += (_, _) => chooseFolder();
        menu.Items.Add(action);
        menu.Items.Add(new ToolStripSeparator());
    }

    internal static string FitProjectFolderMenuText(string path, int limit = ProjectFolderMenuTextLimit)
    {
        if (path.Length <= limit) return path;
        int head = (limit - 1) / 2;
        return path[..head] + "…" + path[^(limit - 1 - head)..];
    }

    internal Func<string?, string?>? ProjectFolderPickerOverride { get; set; }
    internal Func<ZoneView, ZoneDeleteMode?>? ConfirmDeleteZoneOverride { get; set; }

    private void ChooseProjectFolder(OverviewOverlay pass, Guid zoneId)
    {
        if (_placeholderWorkspace == null) return;
        WorkspaceDialogs.ChooseProjectFolder(pass, _placeholderWorkspace, zoneId,
            report: msg => _zoneWindow?.Report(msg),
            folderPicker: ProjectFolderPickerOverride);
    }

    private void DeleteProjectZone(OverviewOverlay pass, Guid zoneId)
    {
        var zone = _zones?.Items.FirstOrDefault(z => z.Id == zoneId);
        if (zone == null) return;

        ZoneDeleteMode? mode;
        if (ConfirmDeleteZoneOverride != null)
            mode = ConfirmDeleteZoneOverride(zone);
        else
        {
            var dialog = WorkspaceInteractionDialogs.CreateDeleteAreaDialog(pass.Handle, zone.Name, out var getResult);
            mode = ShowCanvasModal(dialog) == true ? getResult() : null;
        }

        if (mode == null) return;

        if (mode.Value == ZoneDeleteMode.Everything)
        {
            var subtree = _zones?.Subtree(zone.Id) ?? [];
            var allItemIds = subtree.SelectMany(z => z.ItemIds).ToHashSet();

            if (_placeholderWorkspace != null)
            {
                var zoneRect = zone.Bounds;
                var itemsToDelete = _placeholderWorkspace.Document.Items
                    .Where(i => i.DesktopId == _zoneDesktop && (allItemIds.Contains(i.Id) || TemporaryAreaLayout.ContainsCenter(zoneRect, i.Bounds)))
                    .Select(i => i.Id)
                    .ToList();

                foreach (var itemId in itemsToDelete)
                {
                    _placeholderWorkspace.Forget(itemId);
                }
            }

            if (_annotationDocument != null)
            {
                var zRect = new CanvasRect(zone.Bounds.X, zone.Bounds.Y, zone.Bounds.W, zone.Bounds.H);
                var notesToDelete = _annotationDocument.Items
                    .Where(a => a.DesktopId == _zoneDesktop && !HiddenByPlugDocking(a)
                        && CanvasSelection.Contains(zRect, CanvasSelection.Center(a.Bounds)))
                    .Select(a => a.Id)
                    .ToArray();

                if (notesToDelete.Length > 0)
                {
                    DeleteAnnotationsWithDissolution(_zoneDesktop, notesToDelete);
                    _annotationStore?.Save();
                }
            }

            if (_zones != null)
            {
                foreach (var child in subtree.Where(c => c.Id != zone.Id))
                {
                    _zones.Remove(child.Id);
                }
            }
        }

        if (_zones != null)
        {
            _zones.Remove(zone.Id);
        }
        else if (_placeholderWorkspace != null)
        {
            _placeholderWorkspace.Zones.Remove(zone.Id);
        }

        if (_dissolutionLayer != null && _zoneDesktop == _annotationDesktop())
            _dissolutionLayer.Spawn(new CanvasRect(zone.Bounds.X, zone.Bounds.Y, zone.Bounds.W, zone.Bounds.H), zone.Color);
        Selection.Clear();
        CleanOrphanedArrows();
        RefreshZoneLayout();
        ReconcileVisuals();
    }
}

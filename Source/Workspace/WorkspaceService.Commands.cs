using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop.Workspace;

// User actions on saved places and explicit window linking.
internal sealed partial class WorkspaceService
{
    public void Open(Guid id) => RunItemCommand(id, item => Open(item, focusPlaceholder: true));
    public void FocusItem(Guid id) => RunItemCommand(id, FocusItem);
    public void CloseToPlaceholder(Guid id) => RunItemCommand(id, CloseToPlaceholder);
    public void Forget(Guid id) => RunItemCommand(id, Forget);

    private void FocusItem(WorkspaceItem item)
    {
        item = MainCopy(item);
        if (item.Bounds.InInventory) { InventoryRequested?.Invoke(item.Id); return; }
        if (IsOpen(item)) { Open(item); return; }
        if (_cards.TryGetValue(item.Id, out var card)) Focus(card.Handle, item.Bounds);
    }

    private void Focus(IntPtr handle, WorldRect bounds)
    {
        var screen = _windowActions.Viewport;
        _canvas.CenterOn(bounds.X, bounds.Y, bounds.W, bounds.H, screen.Width, screen.Height);
        _canvas.Commit();
        _windowActions.Focus(handle, (_api.GetWindowStyle(handle) & (int)WINDOW_STYLE.WS_MINIMIZE) != 0);
    }

    private void CloseToPlaceholder(WorkspaceItem item)
    {
        item = MainCopy(item);
        if (BoundWindow(item.Id) is not { } live) return;
        Capture(); Save();
        if (Find(item.Id) != item || BoundWindow(item.Id) != live) return;
        // Normal close: application save prompts and cancellation still work.
        _windowActions.RequestClose(live.Identity.Handle);
    }

    private void Forget(WorkspaceItem item)
    {
        if (item.IsMainCopy && item.CopyGroupId != Guid.Empty)
        {
            Capture();
            var successor = Document.Items.FirstOrDefault(i => i.Id != item.Id
                && i.CopyGroupId == item.CopyGroupId && i.DesktopId == item.DesktopId);
            if (successor != null) PromoteCopy(successor);
        }
        if (item.Bounds.InInventory && IsOpen(item) && !DropFromInventory(item.Id)) return;
        if (BoundWindow(item.Id) is { } live) { live.Forgotten = true; _bindings.Unbind(live); }
        _launching.Remove(item.Id);
        _launchBaselines.Remove(item.Id);
        _ambiguous.Remove(item.Id);
        _queued.Remove(item.Id);
        _launchMessages.Remove(item.Id);
        Document.Items.Remove(item);
        Zones.ForgetItem(item.Id);
        RemoveCard(item.Id);
        EnsureCards();
        Save(); Changed?.Invoke();
    }

    public IReadOnlyList<WorkspaceLinkCandidate> LinkCandidates(Guid id)
    {
        if (FindMain(id) is not { } item || item.DesktopId != _desktop) return Array.Empty<WorkspaceLinkCandidate>();
        // The place's own window is already excluded: it is bound to a deliberate
        // place, and a linked window cannot be linked twice. A place that still
        // owns a window must not hide the other windows of the same application.
        var own = BoundWindow(item.Id);
        return _bindings.Windows.Where(live => CanLink(live, item))
            .Where(live => own == null || live.Identity.Handle != own.Identity.Handle)
            .Select(live => new WorkspaceLinkCandidate(live.Token,
                $"{_api.GetWindowTitle(live.Identity.Handle)}  [PID {live.Identity.ProcessId}, window 0x{live.Identity.Handle.ToInt64():X}]"))
            .ToArray();
    }

    private bool CanLink(WorkspaceLiveWindow live, WorkspaceItem item)
        => !live.Forgotten && (!live.ItemId.HasValue || Find(live.ItemId.Value)?.Placement == WorkspacePlacement.Temporary)
            && MatchesLinkWindow(live, item);

    private bool MatchesLinkWindow(WorkspaceLiveWindow live, WorkspaceItem item)
        => !live.Forgotten && _api.IsWindowVisible(live.Identity.Handle)
            && _desktops.IsOnCurrentDesktop(live.Identity.Handle) && StillCurrent(live)
            && _windowInspector.Inspect(live.Identity.Handle) is { } observed
            && (WorkspaceAppIdentity.Same(observed.Exe, item.ExecutablePath)
                || (item.IsFolder && _identity.ReadDefaultFolderHandler() is { } handler
                    && WorkspaceAppIdentity.Same(observed.Exe, handler)
                    && WorkspaceTargetIdentity.FolderTitleMatches(_api.GetWindowTitle(live.Identity.Handle), item.Target)))
            && ((item.WebResource?.ProfilePath ?? item.ChromeProfilePath).Length == 0 || _windowInspector.ReadChromeProfile(live.Identity.Handle, observed.Exe) is not { } profile
                || string.Equals(item.WebResource?.ProfilePath ?? item.ChromeProfilePath, profile, StringComparison.OrdinalIgnoreCase));

    public string? LinkCandidateHint(Guid id)
    {
        if (FindMain(id) is not { } item || item.DesktopId != _desktop) return null;
        int bound = _bindings.Windows.Count(live => live.ItemId.HasValue
            && Find(live.ItemId.Value) is { Placement: not WorkspacePlacement.Temporary } && MatchesLinkWindow(live, item));
        return bound switch
        {
            0 => null,
            1 => "A matching open window is already linked to another saved place. A window can only be linked to one place at a time.",
            _ => $"{bound} matching open windows are already linked to other saved places. A window can only be linked to one place at a time."
        };
    }

    public bool LinkWindow(Guid id, Guid candidateToken)
    {
        using var writer = BeginExplicitPlacement();
        if (!writer.HasValue) return false;
        if (FindMain(id) is not { } item || item.DesktopId != _desktop
            || _bindings.ForToken(candidateToken) is not { } live || !CanLink(live, item)
            || _windowInspector.Inspect(live.Identity.Handle) is not { } observed || observed.Identity != live.Identity) return false;
        DetachTemporary(live);
        // The place may still own another window, for example a minimized one.
        // Release it so the chosen window can take the place. The released window
        // cannot take the place back: a bound place is never a candidate.
        if (BoundWindow(item.Id) is { } previous && previous.Identity.Handle != live.Identity.Handle)
        {
            _bindings.Unbind(previous);
            previous.NeedsInitialMatch = true;
        }
        if (!_bindings.Bind(live, item.Id)) return false;
        item.ExecutablePath = observed.Exe;
        item.Title = _api.GetWindowTitle(live.Identity.Handle);
        if (item.CaptureChromeProfile && _windowInspector.ReadChromeProfile(live.Identity.Handle, item.ExecutablePath) is { } profile) item.ChromeProfilePath = profile;
        RestoreBinding(live, item);
        EnsureCards(); Save(); PublishTemporaryAreaChange(); Changed?.Invoke();
        return IsOpen(item);
    }
}

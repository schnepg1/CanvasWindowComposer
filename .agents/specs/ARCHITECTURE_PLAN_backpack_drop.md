# Backpack drop through the folded panel

The mouse-up path calls Cancel before Dropped. BackpackWindow and BackpackPanel restore their expanded layout on DraggingChanged(false), so InventoryViewport rejects the pointer or moves the item away from its preview. Keep the current screen-space reservation through synchronous placement.

- [ ] Tests/Overlays/DrawerDragFeedbackNativeTests.cs — extend BothDrawersKeepCaptureAndDropAtThePreviewedPositionWhenZoomedOut with an inventory case inside the expanded rectangle below the folded badge. Calculate preview after Move and layout, convert the release point from screen coordinates again, verify the badge is excluded, placement matches preview and capture clears. Keep existing side and temporary cases.
- [ ] Source/Overlays/Temporary/DrawerRowDrag.cs — in Release(Point), finish a valid drop before notifying DraggingChanged(false). Disarm capture safely to avoid reentrant cancellation and guarantee cleanup in finally. Preserve click, cancellation, cross-drawer transfers and invalid drops. No public API change, new threads, native resources or rendering changes.
- [ ] Run Tools/Run-Tests.ps1 -Changed -Half Fast on main. Once Canvas is closed run Tools/Run-Tests.ps1 -Filter "FullyQualifiedName~DrawerDragFeedbackNativeTests" using the serialized runner and Global\CanvasWindowComposer.Tests mutex. Do not disturb a live session.

# Baseline test failures on `main`

- **Purpose**: the list of failing tests for the agent that plans the fix work.
- **Repository**: `CanvasWindowComposer`, branch `main` at `ae058c359e9bdce794749d540a0a4cbb569f38a1`.
- **Run directory**: `TestResults/run-20261213-172827-17900`.
- **Command**: `powershell.exe -NoProfile -ExecutionPolicy Bypass -File Tools/Run-Tests.ps1 -Configuration Release -NoPrompt`.
- **Build before the run**: 0 errors, 0 warnings.
- **Source of this file**: the `.trx` files of that run. Nothing here comes from memory.

## Counts

| Item | Result |
| :--- | :--- |
| Failing tests, total | **28** |
| Unit run (`Category!=Native*`), failing | 20 of 2 544 |
| Native run (`Category=Native*`), failing | 8 of 335 |
| Module tests (`CanvasDesktop.Ai.Tests.dll`) | 223 of 223 pass |
| Dictation tests (`CanvasDesktop.Dictation.Tests.dll`) | 62 of 62 pass |

Every failing test is in `CanvasDesktop.Tests.dll`. "Unit" and "native" below say which of the
two runs found it.

## Old or new

- A second full run on `25b4685` (same command, throw-away worktree, run
  `run-20261213-185536-20968`) gave **32 failures: 22 unit, 10 native**.
- **27 of the 28 tests below also fail at `25b4685`.** They are old.
- **1 is new**: `CanvasPanelNativeTests.PanelsStayClickableAfterModeChangesAndClosingBackpackWithoutWaitingForARefresh`.
  It passed at `25b4685`.
- Five tests failed at `25b4685` and pass on `main`: `BackgroundAssetsTests.MultipleVisibleImagesAboveTheBudgetSettleInsteadOfReloadingForever`,
  `CodexOutputNotifyTests.ResolvesConfigThroughSelectedBatchLauncherWithoutActivatingSession`,
  `TemporaryDrawerViewTests.StartingAnotherDragCancelsThePendingSingleClickNavigation`,
  `ZoneOverviewIntegrationTests.ProjectsWindowKeepsUnsavedEditsAcrossCanvasToggles`,
  `ZoneOverviewIntegrationTests.ProjectsWindowRemainsAboveCanvasAndSurvivesCanvasToggles`.
  They are not in the list below. Treat them as unstable tests.

---

## 1. `CanvasDesktop.Tests.ActiveWindowPlaceholderGlowTests.ActiveCardGlowModulatesWithTimestamp`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.ActiveWindowPlaceholderGlowTests` — unit run.
- **Error**: `Peak pulse alpha (0) should be greater than trough alpha (14)`
- **Code**: `Tests/Workspace/ActiveWindowPlaceholderGlowTests.cs:140`
- **At `25b4685`**: also fails.

## 2. `CanvasDesktop.Tests.ActiveWindowPlaceholderGlowTests.ActiveCardRendersDistinguishedBackgroundAndAnimatedGlow`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.ActiveWindowPlaceholderGlowTests` — unit run.
- **Error**: `Assert.InRange() Failure: Value not in range` — range (40 - 52), actual `0`
- **Code**: `Tests/Workspace/ActiveWindowPlaceholderGlowTests.cs:56`
- **At `25b4685`**: also fails.

## 3. `CanvasDesktop.Tests.ActiveWindowPlaceholderGlowTests.MinimizedCardRendersDeepOceanTealBackgroundAndCalmGlow`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.ActiveWindowPlaceholderGlowTests` — unit run.
- **Error**: `Assert.InRange() Failure: Value not in range` — range (40 - 52), actual `0`
- **Code**: `Tests/Workspace/ActiveWindowPlaceholderGlowTests.cs:101`
- **At `25b4685`**: also fails.

## 4. `CanvasDesktop.Tests.ActiveWindowPlaceholderGlowTests.OccluderAboveActiveCardClipsItsGlow`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.ActiveWindowPlaceholderGlowTests` — unit run.
- **Error**: `Bottom unoccluded glow should be drawn`
- **Code**: `Tests/Workspace/ActiveWindowPlaceholderGlowTests.cs:191`
- **At `25b4685`**: also fails.

## 5. `CanvasDesktop.Tests.AgentCardTests.AgentCardInteraction_DoesNotLaunchDetachedPopupWindow_AndHandlesInPlaceControls`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.AgentCardTests` — unit run.
- **Error**: `Assert.True() Failure` — expected `True`, actual `False`
- **Code**: `Tests/Ai/AgentCardTests.cs:445`
- **At `25b4685`**: also fails.

## 6. `CanvasDesktop.Tests.AgentCardTests.ExpandingCollapsedAgentCardAlsoFliesToIt`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.AgentCardTests` — unit run.
- **Error**: `Assert.InRange() Failure: Value not in range` — range (0 - 6), actual `16`
- **Code**: `Tests/Ai/AgentCardTests.cs:363`
- **At `25b4685`**: also fails.

## 7. `CanvasDesktop.Tests.AgentContextRadiusOverlayTests.SurfaceClipsAndPaintsPassiveCircleBelowChromeAndDraftAboveItWithoutAnimation`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.AgentContextRadiusOverlayTests` — unit run.
- **Error**: `Assert.Contains() Failure: Filter not matched in collection` — collection `[18, 19, 20, 21, 22]`
- **Code**: `Tests/Ai/AgentContextRadiusOverlayTests.cs:80`
- **At `25b4685`**: also fails.

## 8. `CanvasDesktop.Tests.AnnotationTextReviewRegressionTests.FullHeightNotesKeepTheEndCaretOutsideTheFormattingToolbar`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.AnnotationTextReviewRegressionTests` — unit run.
- **Error**: `Assert.False() Failure` — expected `False`, actual `True`
- **Code**: `Tests/CanvasView/AnnotationTextReviewRegressionTests.cs:171`
- **At `25b4685`**: also fails.

## 9. `CanvasDesktop.Tests.CanvasPanelNativeTests.PanelsStayClickableAfterModeChangesAndClosingBackpackWithoutWaitingForARefresh`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.CanvasPanelNativeTests` — native run.
- **Error**: `Assert.Equal() Failure: Values differ` — expected `43911228`, actual `18025562`
- **Code**: `Tests/CanvasView/CanvasPanelNativeTests.cs:180`
- **At `25b4685`**: **passes**. This one is new on `main`.

## 10. `CanvasDesktop.Tests.DynamicLodTests.RapidMotionStateChurnDoesNotLeakWireframeCountsOrLabels`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.DynamicLodTests` — unit run.
- **Error**: `Assert.Equal() Failure: Values differ` — expected `1`, actual `0`
- **Code**: `Tests/CanvasView/DynamicLodTests.cs:493`
- **At `25b4685`**: also fails.

## 11. `CanvasDesktop.Tests.OverviewToolIntegrationTests.WindowDoubleClickStillNavigatesAfterTheSecondMouseDownAcquiresOwnership`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.OverviewToolIntegrationTests` — native run.
- **Error**: `Assert.Equal() Failure: Values differ` — expected `Hidden`, actual `Zooming`
- **Code**: `Tests/Overlays/OverviewToolIntegrationTests.cs:33`
- **At `25b4685`**: also fails.

## 12. `CanvasDesktop.Tests.OverviewWindowInteractionIntegrationTests.InteractControlWheelPansCanvasWithoutActivatingApp`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.OverviewWindowInteractionIntegrationTests` — native run.
- **Error**: `Assert.Equal() Failure: Values differ` — expected `1`, actual `0,9`
- **Code**: `Tests/Overlays/OverviewWindowInteractionIntegrationTests.cs:288`
- **At `25b4685`**: also fails.

## 13. `CanvasDesktop.Tests.PlaceholderIconRenderingTests.CloseUpFolderUsesADpiSizedIconAboveItsTitleAndOverviewCachesOnlyText`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.PlaceholderIconRenderingTests` — unit run.
- **Error**: `Assert.InRange() Failure: Value not in range` — range (142,5 - 145,5), actual `135,6`
- **Code**: `Tests/Workspace/PlaceholderIconRenderingTests.cs:21`
- **At `25b4685`**: also fails.

## 14. `CanvasDesktop.Tests.PlaceholderIconRenderingTests.DistantIconFillsAvailableHeightStaysCenteredAndHasNoTitle(zoom: 0,02)`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.PlaceholderIconRenderingTests` — unit run.
- **Error**: `Assert.Equal() Failure: Values differ` — expected `255`, actual `121`
- **Code**: `Tests/Workspace/PlaceholderIconRenderingTests.cs:88`
- **At `25b4685`**: also fails.

## 15. `CanvasDesktop.Tests.PlaceholderIconRenderingTests.DistantIconFillsAvailableHeightStaysCenteredAndHasNoTitle(zoom: 0,10000000000000001)`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.PlaceholderIconRenderingTests` — unit run.
- **Error**: `Assert.Equal() Failure: Values differ` — expected `255`, actual `198`
- **Code**: `Tests/Workspace/PlaceholderIconRenderingTests.cs:88`
- **At `25b4685`**: also fails.

## 16. `CanvasDesktop.Tests.PlaceholderIconRenderingTests.DistantIconFillsAvailableHeightStaysCenteredAndHasNoTitle(zoom: 0,25)`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.PlaceholderIconRenderingTests` — unit run.
- **Error**: `Assert.Equal() Failure: Values differ` — expected `255`, actual `198`
- **Code**: `Tests/Workspace/PlaceholderIconRenderingTests.cs:88`
- **At `25b4685`**: also fails.

## 17. `CanvasDesktop.Tests.PlaceholderIconRenderingTests.OneCachedOverlayKeepsItsIconVisibleAndGrowsItsShareSmoothlyWithZoom`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.PlaceholderIconRenderingTests` — unit run.
- **Error**: `Assert.InRange() Failure: Value not in range` — range (95 - 97), actual `63`
- **Code**: `Tests/Workspace/PlaceholderIconRenderingTests.cs:58`
- **At `25b4685`**: also fails.

## 18. `CanvasDesktop.Tests.ShapeEditorTests.ShapeEditorUIAllowsStylingDepthAndDimensions`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.ShapeEditorTests` — native run.
- **Error**: `System.InvalidOperationException : Sequence contains no matching element`
- **Code**: `Tests/CanvasView/ShapeEditorTests.cs:127`
- **At `25b4685`**: also fails.

## 19. `CanvasDesktop.Tests.ShapeEditorTests.ShapeVisualRendersSolidTintedAndOutlineFills(kind: Ellipse)`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.ShapeEditorTests` — native run.
- **Error**: `Assert.Equal() Failure: Values differ` — expected `42`, actual `0`
- **Code**: `Tests/CanvasView/ShapeEditorTests.cs:409`
- **At `25b4685`**: also fails. The `kind: Rectangle` case passes.

## 20. `CanvasDesktop.Tests.UnifiedDockTests.DockFollowsTaskbarSettingImmediatelyAndAcrossCanvasModeChanges`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.UnifiedDockTests` — native run.
- **Error**: `Assert.InRange() Failure: Value not in range` — range (0 - 4), actual `8`
- **Code**: `Tests/CanvasView/UnifiedDockTests.cs:372`
- **At `25b4685`**: also fails.

## 21. `CanvasDesktop.Tests.WebResourcePlacementNativeTests.SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement(keyboard: False)`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.WebResourcePlacementNativeTests` — native run.
- **Error**: `Assert.Equal() Failure: Values are not within 5 decimal places` — expected `0,729`, actual `0,8019`
- **Code**: `Tests/Workspace/WebResourcePlacementNativeTests.cs:144`
- **At `25b4685`**: also fails.

## 22. `CanvasDesktop.Tests.WebResourcePlacementNativeTests.SmallWorkAreaCanZoomOutAndPanWithoutCancellingPlacement(keyboard: True)`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.WebResourcePlacementNativeTests` — native run.
- **Error**: `Assert.Equal() Failure: Values are not within 5 decimal places` — expected `0,729`, actual `0,8019`
- **Code**: `Tests/Workspace/WebResourcePlacementNativeTests.cs:144`
- **At `25b4685`**: also fails.

## 23. `CanvasDesktop.Tests.WorkspaceApplicationSettingsTests.MenuUpdatesMoveGenericTargetsIntoAdvancedWithoutLosingOrDuplicatingActions`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.WorkspaceApplicationSettingsTests` — unit run.
- **Error**: `Assert.Equal() Failure: Values differ` — expected `2`, actual `3`
- **Code**: `Tests/Workspace/WorkspaceApplicationSettingsTests.cs:64`
- **At `25b4685`**: also fails.

## 24. `CanvasDesktop.Tests.WorkspaceViewTests.DistantCardRendersRectangleAndTitleWithoutPixelsOrHitsOutsideItsBounds`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.WorkspaceViewTests` — unit run.
- **Error**: `Assert.Equal() Failure: Values differ` — expected `0`, actual `52`
- **Code**: `Tests/Workspace/WorkspaceViewTests.cs:90`
- **At `25b4685`**: also fails.

## 25. `CanvasDesktop.Tests.WorkspaceViewTests.FadingCardUsesCurrentGeometryClippingAndOneTitleAboveTheOldThreshold`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.WorkspaceViewTests` — unit run.
- **Error**: `Assert.InRange() Failure: Value not in range` — range (126 - 129), actual `182`
- **Code**: `Tests/Workspace/WorkspaceViewTests.cs:63`
- **At `25b4685`**: also fails.

## 26. `CanvasDesktop.Tests.WorkspaceViewTests.OverviewCardSnapshotYieldsToHigherWindows`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.WorkspaceViewTests` — unit run.
- **Error**: `Assert.True() Failure` — expected `True`, actual `False`
- **Code**: `Tests/Workspace/WorkspaceViewTests.cs:241`
- **At `25b4685`**: also fails.

## 27. `CanvasDesktop.Tests.ZoneResizeTests.MicroBeaconHasNoResizeHandlesOrHitTargets(hitTarget: False)`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.ZoneResizeTests` — unit run.
- **Error**: `Assert.Equal() Failure: Values differ` — expected `4`, actual `0`
- **Code**: `Tests/Workspace/ZoneResizeTests.cs:82`
- **At `25b4685`**: also fails.

## 28. `CanvasDesktop.Tests.ZoneResizeTests.MicroBeaconHasNoResizeHandlesOrHitTargets(hitTarget: True)`

- **Suite**: `CanvasDesktop.Tests.dll`, `CanvasDesktop.Tests.ZoneResizeTests` — unit run.
- **Error**: `Assert.Equal() Failure: Values differ` — expected `4`, actual `0`
- **Code**: `Tests/Workspace/ZoneResizeTests.cs:82`
- **At `25b4685`**: also fails.

---

## Pass when run alone

Each failing test method above was then run by itself on `main` through
`Tools/Run-Tests.ps1 -NoBuild -NoPrompt -Filter "FullyQualifiedName~<method>"`.

**One test passes alone: `CanvasDesktop.Tests.UnifiedDockTests.DockFollowsTaskbarSettingImmediatelyAndAcrossCanvasModeChanges`.**
The other 27 fail alone too. So they are not failures caused by test order.

# Code Review Report

- **Task ID**: camera_bookmark_crash_fix
- **Branch**: main (commit 608e6c8)
- **Base Commit**: 5fbc77c
- **Iteration**: 1
- **Verdict**: APPROVED

## Summary
The fix correctly addresses the crash when saving camera bookmarks at magnifier zoom levels (>1.0). The root cause was a mismatch between the camera's actual zoom range (up to `AbsoluteZoomMax` = 10.0) and the bookmark store's validation range (clamped to `ZoomMax` = 1.0). The fix expands the valid range to match the camera's true capacity and makes `Save` fail gracefully with a user-visible ToolTip instead of throwing an unhandled `ArgumentException`.

## Findings

| Severity | File | Line | Issue Description | Recommended Action |
| :--- | :--- | :--- | :--- | :--- |
| Minor | Source/Overlays/Overview/CameraBookmarkStore.cs | 72 | Valid() now accepts zoom up to AbsoluteZoomMax (10.0), but OverviewCamera.MaxZoom is capped at appConfig.MaximumZoom (max 5.0). Bookmarks with zoom 5.0–10.0 can be saved but interactive zoom (SetZoomAroundWorldPoint) will clamp them. Flight navigation handles them correctly. | None required — the wider bound matches Canvas.AbsoluteZoomMax and ensures no valid camera state is rejected. Document in a code comment if desired. |
| Nit | Source/Overlays/Overview/CameraBookmarkStore.cs | 46 | Status message says "zoom must be finite and between 0.002 and 10.0" but ZoomMin is Canvas.ZoomMin (0.002) and AbsoluteZoomMax is Canvas.AbsoluteZoomMax (10.0). Values are correct but hardcoded in the string. | Consider referencing the constants in the message for maintainability, or leave as-is since the bounds are stable. |
| Nit | Tests/CanvasView/CameraBookmarkTests.cs | 102 | Invalid zoom test case uses 10.1 (just above AbsoluteZoomMax). Good boundary test. | None. |
| Nit | Tests/CanvasView/CameraBookmarkOverviewTests.cs | — | Integration tests tagged `[Trait("Category", "NativeRendering")]` — correctly classified as slow half. | None. |

## Detailed Audit

### 1. Cause Correctness ✅
- `OverviewCamera.SyncFrom(Canvas)` (OverviewCamera.cs:38–43) copies `canvas.Zoom` directly without clamping. Canvas zoom reaches `AbsoluteZoomMax` (10.0).
- `_camera.MaxZoom` is set from `_appConfig.MaximumZoom` (default 1.0, up to 5.0 via magnifier setting).
- Old `Valid()` accepted only `[ZoomMin, ZoomMax]` = `[0.002, 1.0]`.
- The fix widens the bound to `AbsoluteZoomMax` (10.0), matching the true maximum the camera can hold. This is the correct contract — the store should accept any camera state the overview can legally produce.

### 2. Recall Usability ✅
- `RecallBookmark` → `NavigateToCamera` → `WindowNavigationFlight.Sample()` interpolates zoom in log space without clamping to `ZoomMax`.
- `AdvanceWindowNavigation` calls `_camera.SetTo(frame.X, frame.Y, frame.Zoom)` which accepts any finite zoom.
- `OverviewCamera.SetTo` (line 30–35) sets zoom directly; only `SetZoomAroundWorldPoint` clamps to `MaxZoom` (used for interactive zoom, not flight).
- Bookmarks saved at zoom 2.0–5.0 (magnifier range) or up to 10.0 are fully recallable and animate correctly.

### 3. Other Callers of `Save` ✅
- Only one caller: `HandleCameraBookmarkKey` in OverviewManager.CameraBookmarks.cs:57.
- It already handles `bool saved` and displays `Status` via ToolTip on failure (lines 58–59, 67–68).
- No other code paths call `Save` or depend on it throwing.

### 4. Status Message & Display ✅
- New message: "Camera bookmark could not be saved: invalid camera (zoom must be finite and between 0.002 and 10.0)."
- `HandleCameraBookmarkKey` shows `Status` in the ToolTip when `saved == false` (line 59).
- No exception escapes; user gets visible feedback.

### 5. Test Assertions & Classification ✅
- `InvalidCameraCannotEnterMemoryOrDisk`: now asserts `Assert.False(store.Save(...))` + `Assert.NotNull(store.Status)` + `Assert.False(File.Exists(...))` — verifies graceful failure and no disk write.
- Boundary updated from 1.1 → 10.1 (above `AbsoluteZoomMax`).
- New test `MagnifierZoomLevelsCanBeSavedAsBookmarks` verifies zoom 2.0 and 5.0 persist across reload.
- All tests in `Tests/CanvasView/` (fast half, no UI windows) — correct classification.
- Integration tests in `CameraBookmarkOverviewTests.cs` tagged `[Trait("Category", "NativeRendering")]` — correctly in slow half.

### 6. Repo Hygiene ✅
- No build artifacts, bin/obj, or unrelated edits.
- Commit message explains the cause and fix clearly.
- Note file `.agents/reviews/NOTE_camera_bookmark_crash.md` documents the root cause.

## Test Verification Assessment
- Unit tests (fast half): PASS (33 camera bookmark tests)
- Native desktop tests (slow half): Not re-run by reviewer, but existing suite covers the integration path via `CameraBookmarkOverviewTests`.
- Coverage adequacy: SUFFICIENT — new test exercises magnifier zoom save/recall/persist; boundary test exercises rejection.

## Recommendation & Next Step
**Verdict: APPROVED** — No Blockers or Majors. The fix is minimal, correct, and well-tested. Proceed to Merger stage.
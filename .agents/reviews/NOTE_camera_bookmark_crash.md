# Camera Bookmark Crash Fix

## Cause
The crash occurred when pressing Ctrl+1 to save a camera bookmark while the overview camera had a magnifier zoom level (> 1.0). 

`OverviewCamera.SyncFrom(Canvas)` copies `canvas.Zoom` directly without clamping. The canvas can hold zoom up to `AbsoluteZoomMax` (10.0), and the overview camera's `MaxZoom` is set to `_appConfig.MaximumZoom` (up to 5.0 for the magnifier feature). However, `CameraBookmarkStore.Valid` only accepted zoom in `[ZoomMin, ZoomMax]` = `[0.002, 1.0]`. When `Save` received a camera with zoom > 1.0, it threw `ArgumentException("Invalid camera bookmark.")`, which propagated out of the key handler and crashed the app.

## Fix
1. **Expanded `Valid` range** in `CameraBookmarkStore.cs`: Changed the upper bound from `OverviewCamera.ZoomMax` (1.0) to `OverviewCamera.AbsoluteZoomMax` (10.0), matching the true maximum zoom the camera can hold.

2. **Made `Save` fail gracefully** in `CameraBookmarkStore.cs`: Instead of throwing `ArgumentException` for invalid cameras, `Save` now returns `false` and sets a descriptive `Status` message. The key handler (`HandleCameraBookmarkKey`) already displays `Status` via ToolTip, so the user gets feedback instead of a crash.

3. **Updated tests** in `CameraBookmarkTests.cs`:
   - Changed `InvalidCameraCannotEnterMemoryOrDisk` to expect `false` + `Status` instead of `ArgumentException`
   - Updated invalid zoom test case from 1.1 to 10.1 (above `AbsoluteZoomMax`)
   - Added new test `MagnifierZoomLevelsCanBeSavedAsBookmarks` verifying zoom levels 2.0 and 5.0 persist correctly

## Files Changed
- `Source/Overlays/Overview/CameraBookmarkStore.cs`
- `Tests/CanvasView/CameraBookmarkTests.cs`

## Verification
All 33 camera bookmark tests pass. Fast test suite passes (pre-existing unrelated failures in other test modules are not caused by this change).
# Source/Overlays — Agent Guide

Overlay surfaces and their presentation: overview camera and cards, minimap,
window search, temporary areas, drawers, backpack, annotations and the D3D render
surface. Read [../../AGENTS.md](../../AGENTS.md) first.

`Source/Overlays/Overview/AGENTS.md` adds rules specific to the overview; read it
before changing overview code.

## Namespace

`CanvasDesktop.Overlays`.

## Presentation rules

- **One render pump.** Drawing is driven by `RenderFramePump` and the frame
  schedulers; do not start private timers, `CompositionTarget.Rendering` hooks or
  animation loops per overlay. Schedule through the existing pump so frames stay
  ordered and can be throttled.
- **Dispose native resources deterministically.** D3D surfaces, DWM thumbnails and
  bitmaps are released on the UI thread in `Dispose`/`OnClosed`. Leaked thumbnails
  keep target windows alive and break the exit-restore guarantees.
- **No blocking calls in rendering paths.** Window enumeration, shell lookups and
  file I/O are cached and refreshed asynchronously; the frame callback only reads
  snapshots.
- **Camera limits come from `Canvas`.** `OverviewCamera` reads `Canvas.ZoomMin`,
  `Canvas.ZoomMax`, `Canvas.AbsoluteZoomMax` and `Canvas.ZoomStep`; do not
  reintroduce duplicate literals.
- **Coalesce input.** Pointer and wheel handlers update state and request a frame;
  they must not force synchronous redraws or marshalling per event.

## Overlay layering

`CanvasLayerCoordinator` owns z-order and visibility between the canvas, overview,
minimap, temporary areas and floating panels. New surfaces register with the
coordinator instead of calling `SetWindowPos` on each other.

## Verification

Covered by `Tests/Overlays/` for pure logic and by the serialized native
categories for anything that creates windows, thumbnails or D3D devices. Never run
those suites concurrently with another test run — see
[../../Tests/AGENTS.md](../../Tests/AGENTS.md).

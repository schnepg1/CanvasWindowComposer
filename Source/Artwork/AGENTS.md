# Source/Artwork — Agent Guide

Card, icon and preview artwork: GDI bitmaps, frozen WPF logo textures and the caches
that share them. Read [../../AGENTS.md](../../AGENTS.md) first.

## Contents

| Files | Responsibility |
| :--- | :--- |
| `PlaceholderArtwork.cs` | WinForms card artwork control (icon plus title). |
| `PlaceholderArtworkCache.cs` | Deduplicating LRU cache of GDI symbols and WPF logos (`SharedArtwork`). |
| `WebLogoService.cs`, `WebLogoStore.cs` | Async web-logo resolution, disk cache, browser favicon lookup. |
| `WebLogoBadgeCompositor.cs` | Composites a web logo with the host-browser badge. |

## Rules

- **This is the only layer that may hold imaging types.** `System.Drawing` and
  `System.Windows.Forms` belong here (or in `Source/Overlays/`); `Source/Core/`,
  `Source/System/` and `Source/Workspace/` must stay free of them.
  `Tests/Workspace/SubsystemLayeringTests.cs` guards that boundary.
- **No app-shell references.** Artwork never names `TrayApp` or another
  `Source/Application/` type; take a callback or an interface instead.
- **UI thread owns GDI and WinForms objects.** Bitmaps are created, painted and
  disposed on the UI STA thread; resolution work stays off it and reports back
  through `ArtworkResolved`.
- **Shared bitmaps have one owner.** Eviction from the cache disposes the image;
  a control must not dispose a `SharedArtwork` it does not own.

## Verification

Covered by `Tests/Workspace/` (`PlaceholderArtworkCacheTests`, `WebLogoStoreTests`,
`WebLogoServiceTests`, `WebLogoBadgeCompositorTests`, `PlaceholderIconRenderingTests`).

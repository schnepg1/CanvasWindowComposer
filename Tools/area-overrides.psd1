# Shared code that genuinely carries tests in more than one folder. Add a line only after
# proving the extra folder exercises this file; each line widens test runs.
@{
    # Camera math is the single source for core placement, overlay framing and workspace geometry.
    'Modules/CanvasView/CanvasViewTransform.cs' = @('CanvasView', 'Core', 'Overlays', 'Workspace')
    # Agent-card contracts are asserted by the AI suite and by CanvasView layout tests.
    'Modules/CanvasView/AgentCards/' = @('CanvasView', 'Ai')
    # Telemetry contracts are tested in Tests/Ai/Module/TeamTelemetryTests.cs.
    'Modules/CanvasView/TeamTelemetry.cs' = @('CanvasView', 'Ai')
    'Modules/CanvasView/TeamTelemetryConfig.cs' = @('CanvasView', 'Ai')
    'Modules/CanvasView/TeamTelemetryJson.cs' = @('CanvasView', 'Ai')
    'Modules/CanvasView/WindowsNativeTelemetryProvider.cs' = @('CanvasView', 'Ai')
    # Camera limits are consumed by the overview camera and workspace geometry.
    'Source/Core/Canvas.cs' = @('Core', 'Overlays', 'Workspace')
    # Window enumeration/positioning seam used by core, workspace, overlays and backgrounds.
    'Source/System/IWindowApi.cs' = @('System', 'Core', 'Workspace', 'Overlays', 'Backgrounds')
    'Source/System/Win32WindowApi.cs' = @('System', 'Core', 'Workspace', 'Overlays', 'Backgrounds')
    # Input seams are exercised by the core, overlay and system suites.
    'Source/System/IInputRouter.cs' = @('System', 'Core', 'Overlays')
    'Source/System/Win32InputRouter.cs' = @('System', 'Core', 'Overlays')
    'Source/System/RawMouseInput.cs' = @('System', 'Core', 'Overlays')
    'Source/System/MouseEventRingBuffer.cs' = @('System', 'Core', 'Overlays')
    'Source/System/MouseCurveScaler.cs' = @('System', 'Core', 'Overlays')
    # Display/desktop topology feeds placement, overview and workspace restoration.
    'Source/System/IScreens.cs' = @('System', 'Core', 'Overlays', 'Workspace')
    'Source/System/CachedScreens.cs' = @('System', 'Core', 'Overlays', 'Workspace')
    'Source/System/IVirtualDesktops.cs' = @('System', 'Core', 'Overlays', 'Workspace')
    'Source/System/VirtualDesktopService.cs' = @('System', 'Core', 'Overlays', 'Workspace')
    # Preview capture is exercised by system, canvas-view and background tests.
    'Source/System/DwmThumbnailApi.cs' = @('System', 'CanvasView', 'Overlays', 'Backgrounds')
    'Source/System/WindowPreviewCapture.cs' = @('System', 'CanvasView', 'Overlays', 'Backgrounds')
    'Source/System/WindowPreviewCache.cs' = @('System', 'CanvasView', 'Overlays', 'Backgrounds')
    'Source/System/CachedPreviewWindow.cs' = @('System', 'CanvasView', 'Overlays', 'Backgrounds')
    # Artwork is verified in Tests/Workspace and drawn by placeholder/shape tests.
    'Source/Artwork/' = @('Artwork', 'Workspace', 'CanvasView')
    # Kanban persistence/adapter tests live in Tests/Workspace.
    'Modules/Kanban/' = @('Kanban', 'Workspace')
    # Shared fakes and harnesses affect every test folder.
    # Fakes are shared: a change there can break any area, so a broad run is right for a rare change.
    'Tests/TestDoubles/' = '*'
}

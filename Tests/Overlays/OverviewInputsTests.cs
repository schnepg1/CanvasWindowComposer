using System;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class OverviewInputsTests
{
    [Fact]
    public void GlobalEscapeCancelsPendingInteractionBeforeClosingOverview()
    {
        var h = new Harness();
        h.Overview.TransitionTo(OverviewMode.Zooming);
        h.Overview.PendingInteraction = true;
        h.Input.RaiseEscPressed();
        Assert.Equal(1, h.Overview.EscapeCalls);
        Assert.False(h.Overview.PendingInteraction);
        Assert.Equal(OverviewMode.Zooming, h.Overview.CurrentMode);
        h.Input.RaiseEscPressed();
        Assert.Equal(OverviewMode.Hidden, h.Overview.CurrentMode);
    }

    private sealed class Harness
    {
        public Canvas Canvas = new();
        public FakeClock Clock = new(1000);
        public FakeInputRouter Input = new();
        public FakeOverviewController Overview = new();

        public Harness()
        {
            _ = new OverviewInputs(Overview, Input, Canvas, Clock);
        }
    }

    [Fact]
    public void IntroSkipDrainsQueuedPanZoomAndDragEndWithoutChangingTheSavedCamera()
    {
        var h = new Harness();
        h.Overview.StartupIntroActive = true;
        h.Input.PendingPanDx = 120; h.Input.PendingPanDy = -30;
        h.Input.PendingDragEnded = true; h.Input.PendingZoom = true;
        h.Input.RaiseInputAvailable();
        Assert.False(h.Overview.StartupIntroActive);
        Assert.Equal(0, h.Canvas.CamX); Assert.Equal(0, h.Canvas.CamY);
        Assert.Empty(h.Overview.RecordedDeltas); Assert.Empty(h.Overview.Transitions);
        Assert.Equal(0, h.Overview.ReleaseInertiaCalls);
        Assert.False(h.Input.TryDrainZoom()); Assert.False(h.Input.TryDrainDragEnded());
        Assert.False(h.Input.TryDrainPanDelta(out _, out _));
    }

    [Fact]
    public void IntroSkipButtonHotkeyAndDragDoNotBecomeNormalOverviewCommands()
    {
        var h = new Harness();
        foreach (var signal in new Action[] { h.Input.RaiseDragStarted, h.Input.RaiseButtonDown,
            h.Input.RaiseOverviewHotkey, h.Input.RaiseEscPressed })
        {
            h.Overview.StartupIntroActive = true;
            signal();
            Assert.False(h.Overview.StartupIntroActive);
            Assert.Empty(h.Overview.Transitions);
        }
        h.Overview.ConsumeIntroGesture = true;
        h.Input.RaiseDragStarted();
        Assert.Empty(h.Overview.Transitions); // Raw hook and form messages can describe the same skip gesture.
    }

    [Fact]
    public void RawDragUsedToSkipStaysSuppressedUntilItsReleaseEvenAfterCleanupFinishes()
    {
        var h = new Harness(); h.Overview.StartupIntroActive = true;
        h.Input.RaiseDragStarted();
        h.Overview.ConsumeIntroGesture = false;
        h.Input.QueuePanAndRaise(500, -300);
        Assert.Equal(0, h.Canvas.CamX); Assert.Equal(0, h.Canvas.CamY);
        h.Input.PendingDragEnded = true; h.Input.RaiseInputAvailable();
        Assert.Equal(0, h.Overview.ReleaseInertiaCalls);
        h.Input.RaiseDragStarted();
        h.Input.QueuePanAndRaise(10, 20);
        Assert.Equal(-10, h.Canvas.CamX); Assert.Equal(-20, h.Canvas.CamY);
    }

    // ==================== MOUSE / DRAG ====================

    [Fact]
    public void DragStarted_TransitionsOverviewToPanning()
    {
        var h = new Harness();
        h.Input.RaiseDragStarted();

        Assert.Equal(OverviewMode.Panning, h.Overview.CurrentMode);
    }

    [Fact]
    public void OverviewPanningMode_RegistersExtraPanSurfaces()
    {
        var h = new Harness();
        h.Overview.Monitors.Add((IntPtr)42);

        h.Input.RaiseDragStarted();

        Assert.Equal(1, h.Input.SetExtraCalls);
        Assert.Single(h.Input.ExtraPanSurfaces);
        Assert.Equal((IntPtr)42, h.Input.ExtraPanSurfaces[0]);
    }

    [Fact]
    public void OverviewLeavingPanning_ClearsExtraPanSurfaces()
    {
        var h = new Harness();
        h.Input.RaiseDragStarted();
        Assert.Equal(1, h.Input.SetExtraCalls);

        h.Overview.TransitionTo(OverviewMode.Hidden);

        Assert.Equal(1, h.Input.ClearExtraCalls);
    }

    [Fact]
    public void RawMouseButtonDown_DuringPanning_LeavesStoppingClickToOverlay()
    {
        var h = new Harness();
        h.Input.RaiseDragStarted();
        Assert.Equal(OverviewMode.Panning, h.Overview.CurrentMode);

        h.Input.RaiseButtonDown();

        Assert.Equal(OverviewMode.Panning, h.Overview.CurrentMode);
    }

    [Fact]
    public void MouseButtonDown_NotInPanning_DoesNothing()
    {
        var h = new Harness();
        Assert.Equal(OverviewMode.Hidden, h.Overview.CurrentMode);

        h.Input.RaiseButtonDown();

        Assert.Empty(h.Overview.Transitions);
    }

    // ==================== CANVAS INPUT DRAIN ====================

    [Fact]
    public void InputAvailable_DrainPanDelta_PansCanvasAndRecordsForInertia()
    {
        var h = new Harness();
        h.Input.QueuePanAndRaise(dx: 10, dy: 5);

        Assert.Equal(-10, h.Canvas.CamX);
        Assert.Equal(-5, h.Canvas.CamY);
        Assert.Single(h.Overview.RecordedDeltas);
        Assert.Equal((10, 5), h.Overview.RecordedDeltas[0]);
    }

    [Fact]
    public void InputAvailable_DragEnded_ReleasesInertia()
    {
        var h = new Harness();
        h.Input.PendingDragEnded = true;
        h.Input.RaiseInputAvailable();

        Assert.Equal(1, h.Overview.ReleaseInertiaCalls);
    }

    [Fact]
    public void InputAvailable_Zoom_TransitionsToZooming()
    {
        var h = new Harness();
        h.Input.PendingZoom = true;
        h.Input.RaiseInputAvailable();

        Assert.Equal(OverviewMode.Zooming, h.Overview.CurrentMode);
        Assert.True(h.Overview.LastZoomOutOnOpen);
    }

    [Fact]
    public void InputAvailable_Zoom_WhileZooming_StaysOpen()
    {
        var h = new Harness();
        h.Overview.TransitionTo(OverviewMode.Zooming);

        h.Input.PendingZoom = true;
        h.Input.RaiseInputAvailable();

        Assert.Equal(OverviewMode.Zooming, h.Overview.CurrentMode);
    }

    // ==================== HOTKEYS ====================

    [Fact]
    public void OverviewHotkey_FromHidden_OpensZooming()
    {
        var h = new Harness();
        h.Input.RaiseOverviewHotkey();
        Assert.Equal(OverviewMode.Zooming, h.Overview.CurrentMode);
        Assert.True(h.Overview.LastZoomOutOnOpen);
    }

    [Fact]
    public void OverviewHotkey_FromZooming_Hides()
    {
        var h = new Harness();
        h.Overview.TransitionTo(OverviewMode.Zooming);
        h.Input.RaiseOverviewHotkey();
        Assert.Equal(OverviewMode.Hidden, h.Overview.CurrentMode);
        Assert.False(h.Overview.LastZoomOutOnOpen);
    }

    [Fact]
    public void DoubleOverviewHotkeyWithinThresholdReturnsToPreviousView()
    {
        var h = new Harness();
        h.Overview.ReturnToPreviousViewResult = true;
        h.Clock.Now = 1000;
        h.Input.RaiseOverviewHotkey();
        Assert.Equal(0, h.Overview.ReturnToPreviousViewCalls);
        Assert.Equal(OverviewMode.Zooming, h.Overview.CurrentMode);
        h.Clock.Now = 1300;
        h.Input.RaiseOverviewHotkey();
        Assert.Equal(1, h.Overview.ReturnToPreviousViewCalls);
        Assert.Single(h.Overview.Transitions);
    }

    [Fact]
    public void SlowSecondOverviewHotkeyTogglesNormallyInsteadOfReturning()
    {
        var h = new Harness();
        h.Overview.ReturnToPreviousViewResult = true;
        h.Clock.Now = 1000;
        h.Input.RaiseOverviewHotkey();
        h.Clock.Now = 1800;
        h.Input.RaiseOverviewHotkey();
        Assert.Equal(0, h.Overview.ReturnToPreviousViewCalls);
        Assert.Equal(OverviewMode.Hidden, h.Overview.CurrentMode);
    }

    [Fact]
    public void OnlyTheShortcutRequestsAutomaticZoomOut()
    {
        var h = new Harness();
        h.Input.RaiseDragStarted();
        Assert.False(h.Overview.LastZoomOutOnOpen);
        h.Input.RaiseOverviewHotkey();
        Assert.Equal(OverviewMode.Zooming, h.Overview.CurrentMode);
        Assert.True(h.Overview.LastZoomOutOnOpen);
        h.Overview.TransitionTo(OverviewMode.Hidden);
        h.Input.PendingZoom = true; h.Input.RaiseInputAvailable();
        Assert.False(h.Overview.LastZoomOutOnOpen);
    }

    // ==================== CAMERA SYNC ====================

    [Fact]
    public void CanvasPan_SyncsOverviewCamera()
    {
        var h = new Harness();
        h.Canvas.Pan(10, 10);

        Assert.Equal(1, h.Overview.SyncCameraCalls);
    }
    [Fact]
    public void AnnotationEditingDrainsGlobalInputAndDiscardsTheRestOfAnInterruptedDrag()
    {
        var h = new Harness();
        h.Overview.TransitionTo(OverviewMode.Zooming);
        h.Overview.CanvasInputSuspended = true;
        h.Input.RaiseDragStarted();
        h.Input.QueuePanAndRaise(30, 40);
        h.Input.PendingZoom = true;
        h.Input.RaiseInputAvailable();
        h.Input.RaiseOverviewHotkey();
        Assert.Equal(OverviewMode.Zooming, h.Overview.CurrentMode);
        Assert.Equal(0, h.Canvas.CamX);
        Assert.Equal(0, h.Canvas.CamY);
        Assert.Empty(h.Overview.RecordedDeltas);
        h.Overview.CanvasInputSuspended = false;
        h.Input.QueuePanAndRaise(5, 5); // Still part of the interrupted raw drag.
        Assert.Equal(0, h.Canvas.CamX);
        h.Input.PendingDragEnded = true;
        h.Input.RaiseInputAvailable();
        h.Input.QueuePanAndRaise(10, 20); // Next gesture is allowed.
        Assert.Equal(-10, h.Canvas.CamX);
        Assert.Equal(-20, h.Canvas.CamY);
    }

    [Fact]
    public void BackgroundPickerCanAllowOverviewTogglingWhileStillBlockingCanvasGestures()
    {
        var h=new Harness();
        h.Overview.CanvasInputSuspended=true;
        h.Overview.HotkeySuspendedOverride=false;
        h.Input.RaiseOverviewHotkey();Assert.Equal(OverviewMode.Zooming,h.Overview.CurrentMode);
        h.Input.RaiseDragStarted();h.Input.QueuePanAndRaise(30,40);
        h.Input.PendingZoom=true;h.Input.RaiseInputAvailable();
        Assert.Equal(0,h.Canvas.CamX);Assert.Equal(0,h.Canvas.CamY);
        h.Input.RaiseOverviewHotkey();Assert.Equal(OverviewMode.Hidden,h.Overview.CurrentMode);
        h.Overview.HotkeySuspendedOverride=true;
        h.Input.RaiseOverviewHotkey();Assert.Equal(OverviewMode.Hidden,h.Overview.CurrentMode);
    }

    [Fact]
    public void DelayedCoalescedInputKeepsOriginalVelocitySamplesAndReleaseTime()
    {
        var h = new Harness();
        h.Input.PendingPanSamples.AddRange([new(10, 2, 10), new(20, 3, 26)]);
        h.Input.PendingPanDx = 30; h.Input.PendingPanDy = 5;
        h.Input.PanReleaseTimestamp = 30; h.Input.PendingDragEnded = true;
        h.Input.RaiseInputAvailable();
        Assert.Equal(-30, h.Canvas.CamX);
        Assert.Equal(new[] { (10, 2), (20, 3) }, h.Overview.RecordedDeltas);
        Assert.Equal(new long?[] { 10, 26 }, h.Overview.RecordedTimes);
        Assert.Equal(30, h.Overview.ReleasedAt);
        Assert.Empty(h.Input.PendingPanSamples);
    }

    [Fact]
    public void StoppingClickAfterReleaseDoesNotSuppressTheNextRawDrag()
    {
        var h = new Harness();
        h.Input.RaiseDragStarted(); h.Input.PendingDragEnded = true; h.Input.RaiseInputAvailable();
        h.Overview.CanvasInputSuspended = true; h.Input.RaiseButtonDown(); h.Input.RaiseInputAvailable();
        h.Overview.CanvasInputSuspended = false; h.Overview.TransitionTo(OverviewMode.Hidden);
        h.Input.RaiseDragStarted(); h.Input.QueuePanAndRaise(10, 20);
        Assert.Equal(-10, h.Canvas.CamX); Assert.Equal(-20, h.Canvas.CamY);
    }

    [Fact]
    public void ClosingDesktopPanWhileMiddleIsHeldDiscardsMotionUntilRelease()
    {
        var h = new Harness(); h.Input.RaiseDragStarted(); h.Input.QueuePanAndRaise(10, 0);
        h.Overview.TransitionTo(OverviewMode.Hidden); h.Input.QueuePanAndRaise(100, 0);
        Assert.Equal(-10, h.Canvas.CamX);
        h.Input.PendingDragEnded = true; h.Input.RaiseInputAvailable();
        h.Input.RaiseDragStarted(); h.Input.QueuePanAndRaise(20, 0);
        Assert.Equal(-30, h.Canvas.CamX);
    }

}

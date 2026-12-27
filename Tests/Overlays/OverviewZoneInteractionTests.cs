using CanvasDesktop;
using CanvasDesktop.CanvasView;

namespace CanvasDesktop.Tests;

public class OverviewZoneInteractionTests
{
    private static ZoneView Zone() => new(Guid.NewGuid(), "Project", "#60A5FA", new WorldRect { X = 100, Y = 200, W = 800, H = 600 });

    [Fact]
    public void MovePreviewIsRelativeToOriginalAndCancelNeverCommits()
    {
        var zone = Zone(); var gesture = new OverviewZoneInteraction();
        gesture.BeginMove(zone, 120, 230);
        gesture.Update(140, 250); gesture.Update(160, 280);
        Assert.Equal(140, gesture.Preview!.Value.X); Assert.Equal(250, gesture.Preview.Value.Y);
        Assert.Equal(100, zone.Bounds.X);
        gesture.Cancel();
        Assert.False(gesture.Active); Assert.Null(gesture.Preview);
        Assert.Null(gesture.Complete(160, 280, 1));
    }

    [Fact]
    public void ReleaseReturnsFinalWorldDeltaAndSmallClickDoesNothing()
    {
        var gesture = new OverviewZoneInteraction(); var zone = Zone();
        gesture.BeginMove(zone, 0, 0);
        Assert.Null(gesture.Complete(2, 2, 1));
        gesture.BeginMove(zone, 0, 0);
        var result = gesture.Complete(-40, 80, 0.5);
        Assert.Equal(zone.Id, result!.ZoneId); Assert.Equal(-40, result.Dx); Assert.Equal(80, result.Dy);
        Assert.False(gesture.Active);
    }

    [Fact]
    public void GhostPreviewUsesOriginalMemberPositionsAndInvalidDestinationsCannotCommit()
    {
        var gesture = new OverviewZoneInteraction(); var zone = Zone();
        var member = new WorldRect { X = 9999900, Y = 200, W = 400, H = 300 };
        gesture.BeginMove(zone, 0, 0, new[] { member });
        gesture.Update(-100, 20);
        Assert.Equal(9999800, Assert.Single(gesture.Ghosts).X);
        Assert.Null(gesture.Complete(200, 0, 1));
        Assert.Empty(gesture.Ghosts);
    }

    [Fact]
    public void DrawingKeepsExistingMinimumScreenSizeAndResetsArmedState()
    {
        var gesture = new OverviewZoneInteraction(); gesture.Arm(); Assert.True(gesture.Armed);
        gesture.BeginDraw(100, 200);
        Assert.False(gesture.Armed); Assert.Null(gesture.Complete(110, 300, 1));
        gesture.BeginDraw(100, 200);
        var result = gesture.Complete(-100, -200, 0.25);
        Assert.Equal(ZoneGestureKind.Draw, result!.Kind);
        Assert.Equal(-100, result.Bounds.X); Assert.Equal(400, result.Bounds.H);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void HeaderHitAreaUsesSameDpiAndMonitorOffsetAsRendering(double dpi)
    {
        var monitor = new ScreenRect(-1920, 100, 1920, 1080);
        var zone = new WorldRect { X = -1800, Y = 250, W = 900, H = 700 };
        var header = ZoneLabelLayout.Get(zone, 0, 0, 1, monitor, dpi, dpi)!.Value;
        Assert.Equal(120 + 10 * dpi, header.X);
        Assert.Equal(150 - 34 * dpi, header.Y);
        Assert.True(header.Y + header.Height < 150);
        Assert.True(header.Contains(header.X + 2, header.Y + 2));
        Assert.False(header.Contains(header.X, header.Y + header.Height));
        Assert.Equal(28 * dpi, header.Height);
    }

    [Fact]
    public void SemanticZoomTransitionsHeaderToCenterThenImageOnlyMicroBeacon()
    {
        Assert.Equal(0.002, OverviewCamera.ZoomMin);
        var monitor = new CanvasRect(0, 0, 1920, 1080);
        var zone = new WorldRect { X = 1000, Y = 1000, W = 2000, H = 1200 };

        // Detail range (projW = 2000 * 0.20 = 400 >= 260): top-left header with metadata
        var detail = ZoneLabelLayout.GetPresentation(zone, new CanvasViewTransform(0, 0, 0.20, monitor, 1, 1))!.Value;
        Assert.Equal(0.0, detail.CenterProgress);
        Assert.Equal(1.0, detail.TitleOpacity);
        Assert.True(detail.ShowMetadata);
        Assert.False(detail.IsMicroBeacon);

        // Mid-transition (projW = 2000 * 0.10 = 200): between top-left and center
        var mid = ZoneLabelLayout.GetPresentation(zone, new CanvasViewTransform(0, 0, 0.10, monitor, 1, 1))!.Value;
        Assert.InRange(mid.CenterProgress, 0.2, 0.8);
        Assert.Equal(1.0, mid.TitleOpacity);
        Assert.False(mid.IsMicroBeacon);

        // Centered landmark (projW = 2000 * 0.05 = 100): centered, no metadata, larger font
        var centered = ZoneLabelLayout.GetPresentation(zone, new CanvasViewTransform(0, 0, 0.05, monitor, 1, 1))!.Value;
        Assert.Equal(1.0, centered.CenterProgress);
        Assert.Equal(1.0, centered.TitleOpacity);
        Assert.False(centered.ShowMetadata);
        Assert.True(centered.FontSize > detail.FontSize);
        Assert.False(centered.IsMicroBeacon);

        // Fading title (projW = 2000 * 0.03 = 60): title fades out so background image dominates
        var fading = ZoneLabelLayout.GetPresentation(zone, new CanvasViewTransform(0, 0, 0.03, monitor, 1, 1))!.Value;
        Assert.InRange(fading.TitleOpacity, 0.05, 0.95);
        Assert.False(fading.IsMicroBeacon);

        // At 2% zoom the centered title layout is frozen and scaled with the zone rectangle.
        var titleOnlyStart = ZoneLabelLayout.GetPresentation(zone, new CanvasViewTransform(0, 0, 0.02, monitor, 1, 1))!.Value;
        Assert.False(titleOnlyStart.IsMicroBeacon);
        Assert.Equal(1.0, titleOnlyStart.CenterProgress);
        Assert.Equal(1.0, titleOnlyStart.TitleOpacity);
        Assert.False(titleOnlyStart.ShowMetadata);
        Assert.Equal(OverviewZoomDefaults.ZoneCenteredTitleBaseFontSize, titleOnlyStart.FontSize, 3);

        // Below 2% only the centered title remains and it shrinks with the rectangle.
        var titleOnly = ZoneLabelLayout.GetPresentation(zone, new CanvasViewTransform(0, 0, 0.002, monitor, 1, 1))!.Value;
        Assert.False(titleOnly.IsMicroBeacon);
        Assert.Equal(1.0, titleOnly.CenterProgress);
        Assert.Equal(1.0, titleOnly.TitleOpacity);
        Assert.Equal(titleOnlyStart.FontSize / 10, titleOnly.FontSize, 3);
        Assert.Equal(titleOnlyStart.Rect.Width / 10, titleOnly.Rect.Width, 3);
        Assert.Equal(titleOnlyStart.Rect.Height / 10, titleOnly.Rect.Height, 3);
    }

    [Fact]
    public void HiddenTitleAndMicroBeaconDoNotExposeHeaderHitRects()
    {
        var bounds = new WorldRect { X = 100, Y = 100, W = 400, H = 300 };
        var monitor = new CanvasRect(0, 0, 400, 300);
        var hiddenTitleView = new CanvasViewTransform(0, 0, 0.121, monitor);
        var hiddenTitle = ZoneLabelLayout.GetPresentation(bounds, hiddenTitleView)!.Value;
        Assert.False(hiddenTitle.IsMicroBeacon);
        Assert.InRange(hiddenTitle.TitleOpacity, double.Epsilon, 0.01);
        Assert.Null(ZoneLabelLayout.Get(bounds, hiddenTitleView));

        var beaconView = new CanvasViewTransform(0, 0, 0.10, monitor);
        Assert.True(ZoneLabelLayout.GetPresentation(bounds, beaconView)!.Value.IsMicroBeacon);
        Assert.Null(ZoneLabelLayout.Get(bounds, beaconView));
    }

    [Fact]
    public void TitleSlideContinuesGraduallyBelowTitleOnlyZoom()
    {
        var monitor = new CanvasRect(0, 0, 1920, 1080);
        var zone = new WorldRect { X = 0, Y = 0, W = 12000, H = 6000 };
        ZoneLabelPresentation At(double zoom)
            => ZoneLabelLayout.GetPresentation(zone, new CanvasViewTransform(0, 0, zoom, monitor, 1, 1))!.Value;

        var justAbove = At(0.020001);
        var threshold = At(OverviewZoomDefaults.ZoneTitleOnlyZoom);
        Assert.False(justAbove.IsTitleOnly);
        Assert.True(threshold.IsTitleOnly);
        Assert.Equal(justAbove.CenterProgress, threshold.CenterProgress, 3);
        Assert.Equal(justAbove.FontSize, threshold.FontSize, 3);
        Assert.Equal(justAbove.TitleOpacity, threshold.TitleOpacity, 3);
        Assert.InRange(threshold.CenterProgress, 0.01, 0.99);

        var sliding = At(0.016);
        Assert.True(sliding.CenterProgress > threshold.CenterProgress);
        Assert.True(sliding.CenterProgress < 1.0);
        Assert.True(sliding.FontSize < threshold.FontSize);

        var centered = At(OverviewCamera.ZoomMin);
        Assert.Equal(1.0, centered.CenterProgress, 3);
        var view = new CanvasViewTransform(0, 0, OverviewCamera.ZoomMin, monitor, 1, 1);
        var zoneRect = view.WorldToDip(new CanvasRect(zone.X, zone.Y, zone.W, zone.H));
        Assert.Equal(zoneRect.X + zoneRect.Width / 2, centered.Rect.X + centered.Rect.Width / 2, 3);
        Assert.Equal(zoneRect.Y + zoneRect.Height / 2, centered.Rect.Y + centered.Rect.Height / 2, 3);
        Assert.True(centered.Rect.Width < threshold.Rect.Width);
    }

    [Fact]
    public void TitleOnlyKeepsZoneBorderAndCenteredTitle()
        => WorkspaceViewTests.OnSta(() =>
        {
            const int width = 400, height = 300;
            var zone = new ZoneView(Guid.NewGuid(), "Project Atlas", "#60A5FA",
                new WorldRect { X = 10000, Y = 10000, W = 100000, H = 60000 }, MemberCount: 4);
            var surface = new OverviewAnnotationSurface();
            surface.Update(OverviewAnnotationSnapshot.Create([zone], 0, 0, 0.002,
                new(0, 0, width, height), null, false, showHints: false));
            surface.Measure(new System.Windows.Size(width, height));
            surface.Arrange(new System.Windows.Rect(0, 0, width, height));
            surface.UpdateLayout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(surface);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(surface);
            var view = new CanvasViewTransform(0, 0, 0.002, new(0, 0, width, height), dpi.DpiScaleX, dpi.DpiScaleY);
            var zoneRect = view.WorldToDip(new CanvasRect(zone.Bounds.X, zone.Bounds.Y, zone.Bounds.W, zone.Bounds.H));

            int borderPixels = 0;
            int top = (int)Math.Floor(zoneRect.Y) - 2, bottom = (int)Math.Ceiling(zoneRect.Y) + 2;
            int left = (int)Math.Floor(zoneRect.X) + 10, right = (int)Math.Ceiling(zoneRect.X + zoneRect.Width) - 10;
            for (int y = Math.Max(0, top); y <= Math.Min(height - 1, bottom); y++)
                for (int x = Math.Max(0, left); x <= Math.Min(width - 1, right); x++)
                {
                    int i = (y * width + x) * 4;
                    if (pixels[i + 3] > 60 && pixels[i] > 150 && pixels[i + 1] > 100) borderPixels++;
                }
            Assert.True(borderPixels > 50, "The zone border should stay visible at title-only zoom.");

            int centerX = (int)Math.Round(zoneRect.X + zoneRect.Width / 2);
            int centerY = (int)Math.Round(zoneRect.Y + zoneRect.Height / 2);
            int titlePixels = 0;
            for (int y = Math.Max(0, centerY - 4); y <= Math.Min(height - 1, centerY + 4); y++)
                for (int x = Math.Max(0, centerX - 100); x <= Math.Min(width - 1, centerX + 100); x++)
                    if (pixels[(y * width + x) * 4 + 3] > 100) titlePixels++;
            Assert.True(titlePixels > 50, "The title should remain centered in the zone.");
        });

    [Fact]
    public void ZoneTitleOnlyRendersAtMinimumZoom()
        => WorkspaceViewTests.OnSta(() =>
        {
            var zone = new ZoneView(Guid.NewGuid(), "Project Atlas", "#60A5FA",
                new WorldRect { X = 1000, Y = 1000, W = 4000, H = 2400 }, MemberCount: 4);
            var surface = new OverviewAnnotationSurface();
            surface.Update(OverviewAnnotationSnapshot.Create([zone], 0, 0, OverviewCamera.ZoomMin,
                new(0, 0, 400, 300), null, false, showHints: false));
            surface.Measure(new System.Windows.Size(400, 300));
            surface.Arrange(new System.Windows.Rect(0, 0, 400, 300));
            surface.UpdateLayout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(400, 300, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(surface);
            var pixels = new byte[400 * 300 * 4];
            bitmap.CopyPixels(pixels, 1600, 0);
            int lit = Enumerable.Range(0, 400 * 300).Count(i => pixels[i * 4 + 3] > 20);
            Assert.True(lit >= 10);
        });

    [Fact]
    public void MicroBeaconHitAreaMatchesRenderedDipRect()
    {
        var zone = Zone();
        var view = new CanvasViewTransform(-900250, -500250, 0.05, new(0, 0, 1920, 1080), 1.5, 2);
        zone = zone with { Bounds = new WorldRect { X = -900000, Y = -500000, W = 800, H = 480 } };
        var beacon = ZoneLabelLayout.GetPresentation(zone.Bounds, view)!.Value;
        Assert.True(beacon.IsMicroBeacon);

        var dip = beacon.BeaconDipRect;
        var left = new CanvasPoint(dip.X * view.DpiX, (dip.Y + dip.Height / 2) * view.DpiY);
        var right = new CanvasPoint((dip.X + dip.Width) * view.DpiX, left.Y);
        Assert.Equal(zone, ZoneLabelLayout.HitMicroBeacon([zone], view, left));
        Assert.Equal(zone, ZoneLabelLayout.HitMicroBeacon([zone], view, right with { X = right.X - 0.01 }));
        Assert.Null(ZoneLabelLayout.HitMicroBeacon([zone], view, left with { X = left.X - 0.01 }));
        Assert.Null(ZoneLabelLayout.HitMicroBeacon([zone], view, right));

        var detail = new CanvasViewTransform(-900250, -500250, 0.2, new(0, 0, 1920, 1080), 1, 1);
        var header = ZoneLabelLayout.GetPresentation(zone.Bounds, detail)!.Value;
        Assert.False(header.IsMicroBeacon);
        Assert.Null(ZoneLabelLayout.HitMicroBeacon([zone], detail, new(header.Rect.X + 1, header.Rect.Y + 1)));
    }

    [Theory]
    [InlineData(1000, 1000, false)] // Top-left beacon leaves room below the beacon.
    [InlineData(5000, 4000, true)] // Interior beacon leaves room above the beacon.
    public void HoveredMicroBeaconRendersTooltipWithBrightText(int x, int y, bool expectAbove)
        => WorkspaceViewTests.OnSta(() =>
        {
            const int width = 400, height = 300;
            var zone = new ZoneView(Guid.NewGuid(), "Project Atlas", "#60A5FA",
                new WorldRect { X = x, Y = y, W = 2000, H = 1200 }, MemberCount: 4);
            var frame = OverviewAnnotationSnapshot.Create([zone], 0, 0, 0.021,
                new(0, 0, width, height), null, false, showHints: false);

            (int Lit, int Bright) CountTooltipPixels(Guid? hoveredId)
            {
                var surface = new OverviewAnnotationSurface();
                surface.Update(frame with { HoveredBeaconZoneId = hoveredId });
                surface.Measure(new System.Windows.Size(width, height));
                surface.Arrange(new System.Windows.Rect(0, 0, width, height));
                surface.UpdateLayout();
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(surface);
                var beacon = ZoneLabelLayout.GetPresentation(zone.Bounds,
                    new CanvasViewTransform(0, 0, 0.021, new(0, 0, width, height), dpi.DpiScaleX, dpi.DpiScaleY))!.Value.BeaconDipRect;
                int rowStart = Math.Max(0, (int)Math.Floor(expectAbove ? beacon.Y - 38 : beacon.Y + beacon.Height + 2));
                int rowEnd = Math.Min(height, (int)Math.Ceiling(expectAbove ? beacon.Y - 2 : beacon.Y + beacon.Height + 38));
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96,
                    System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(surface);
                var pixels = new byte[width * height * 4];
                bitmap.CopyPixels(pixels, width * 4, 0);
                int lit = 0, bright = 0;
                for (int i = rowStart * width * 4; i < rowEnd * width * 4; i += 4)
                {
                    if (pixels[i + 3] > 20) lit++;
                    if (pixels[i] > 200 && pixels[i + 1] > 200 && pixels[i + 2] > 200) bright++;
                }
                return (lit, bright);
            }

            var idle = CountTooltipPixels(null);
            var hovered = CountTooltipPixels(zone.Id);
            Assert.Equal(idle, CountTooltipPixels(Guid.NewGuid()));
            Assert.True(hovered.Lit > idle.Lit + 1800);
            Assert.True(hovered.Bright > idle.Bright + 80);
        });
}

using System;
using System.Reflection;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public class IkigaiOverviewTests
{
    private sealed class SolidFillLayer(Brush brush) : IOverviewAnnotationLayer
    {
        public void Draw(DrawingContext dc, OverviewAnnotationContext context)
            => dc.DrawRectangle(brush, null, new Rect(0, 0, context.Size.Width, context.Size.Height));
    }

    [Fact]
    public void OpacityForZoomFollowsSmoothstepBetweenActivationAndFullOpacity()
    {
        Assert.Equal(0.0, IkigaiLayout.OpacityForZoom(0.02), 6);
        Assert.Equal(0.0, IkigaiLayout.OpacityForZoom(IkigaiLayout.ActivationZoom), 6);
        Assert.Equal(1.0, IkigaiLayout.OpacityForZoom(IkigaiLayout.FullOpacityZoom), 6);
        Assert.Equal(1.0, IkigaiLayout.OpacityForZoom(0.002), 6);

        double mid = IkigaiLayout.OpacityForZoom((IkigaiLayout.ActivationZoom + IkigaiLayout.FullOpacityZoom) * 0.5);
        Assert.Equal(0.5, mid, 6);

        double prev = 1.0;
        for (double z = IkigaiLayout.FullOpacityZoom; z <= IkigaiLayout.ActivationZoom; z += 0.0005)
        {
            double cur = IkigaiLayout.OpacityForZoom(z);
            Assert.InRange(cur, 0.0, 1.0);
            Assert.True(cur <= prev + 1e-12);
            prev = cur;
        }
    }

    [Fact]
    public void ClassifyAndEvaluatePointCoverAllFifteenSubsetsAndOutside()
    {
        Assert.Equal(IkigaiCircle.None, IkigaiLayout.EvaluatePoint(300_000, 300_000));
        Assert.Null(IkigaiLayout.Classify(IkigaiCircle.None));

        var expected = new (IkigaiCircle Circles, double X, double Y, string Title, string? Description)[]
        {
            // 4 singles
            (IkigaiCircle.Love, 0, -110_000, "What you LOVE", null),
            (IkigaiCircle.GoodAt, -110_000, 0, "What you are GOOD AT", null),
            (IkigaiCircle.Needs, 110_000, 0, "What the world NEEDS", null),
            (IkigaiCircle.PaidFor, 0, 110_000, "What you can be PAID FOR", null),

            // 4 adjacent pairs
            (IkigaiCircle.Love | IkigaiCircle.GoodAt, -64_000, -64_000, "PASSION", null),
            (IkigaiCircle.Love | IkigaiCircle.Needs, 64_000, -64_000, "MISSION", null),
            (IkigaiCircle.GoodAt | IkigaiCircle.PaidFor, -64_000, 64_000, "PROFESSION", null),
            (IkigaiCircle.Needs | IkigaiCircle.PaidFor, 64_000, 64_000, "VOCATION", null),

            // 2 opposite pairs (evaluated via Classify directly since geometric overlap also hits center)
            (IkigaiCircle.Love | IkigaiCircle.PaidFor, double.NaN, double.NaN, "What you LOVE \u00b7 What you can be PAID FOR", null),
            (IkigaiCircle.GoodAt | IkigaiCircle.Needs, double.NaN, double.NaN, "What you are GOOD AT \u00b7 What the world NEEDS", null),

            // 4 triples
            (IkigaiCircle.Love | IkigaiCircle.GoodAt | IkigaiCircle.PaidFor, -48_000, 0,
                "Love \u00b7 Good at \u00b7 Paid for", "Satisfaction, but feeling of uselessness"),
            (IkigaiCircle.Love | IkigaiCircle.GoodAt | IkigaiCircle.Needs, 0, -48_000,
                "Love \u00b7 Good at \u00b7 Needs", "Delight and fullness, but no wealth"),
            (IkigaiCircle.Love | IkigaiCircle.Needs | IkigaiCircle.PaidFor, 48_000, 0,
                "Love \u00b7 Needs \u00b7 Paid for", "Excitement and complacency, but sense of uncertainty"),
            (IkigaiCircle.GoodAt | IkigaiCircle.Needs | IkigaiCircle.PaidFor, 0, 48_000,
                "Good at \u00b7 Needs \u00b7 Paid for", "Comfortable, but feeling of emptiness"),

            // Center
            (IkigaiCircle.Love | IkigaiCircle.GoodAt | IkigaiCircle.Needs | IkigaiCircle.PaidFor, 0, 0, "Ikigai", null),
        };

        Assert.Equal(15, expected.Length);
        foreach (var item in expected)
        {
            if (!double.IsNaN(item.X))
                Assert.Equal(item.Circles, IkigaiLayout.EvaluatePoint(item.X, item.Y));

            var classified = IkigaiLayout.Classify(item.Circles);
            Assert.NotNull(classified);
            Assert.Equal(item.Circles, classified.Circles);
            Assert.Equal(item.Title, classified.Title);
            Assert.Equal(item.Description, classified.Description);
        }

        var centerZone = new WorldRect { X = -1000, Y = -1000, W = 2000, H = 2000 };
        var zoneResult = IkigaiLayout.EvaluateZone(centerZone);
        Assert.NotNull(zoneResult);
        Assert.Equal("Ikigai", zoneResult.Title);
    }

    [Fact]
    public void IkigaiOverviewLayerRendersOnlyWhenVisibleAndBelowActivationZoom()
        => WorkspaceViewTests.OnSta(() =>
        {
            bool visible = true;
            var surface = new OverviewAnnotationSurface();
            surface.SetIkigaiLayer(new IkigaiOverviewLayer(() => visible));

            byte[] Render(double zoom)
            {
                surface.Update(OverviewAnnotationSnapshot.Create([], -160_000, -120_000, zoom,
                    new(0, 0, 800, 600), null, false, showHints: false));
                surface.Measure(new Size(800, 600));
                surface.Arrange(new Rect(0, 0, 800, 600));
                surface.UpdateLayout();
                var bmp = new RenderTargetBitmap(800, 600, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(surface);
                var pixels = new byte[800 * 600 * 4];
                bmp.CopyPixels(pixels, 800 * 4, 0);
                return pixels;
            }

            static bool HasNonTransparentPixels(byte[] pixels)
            {
                for (int i = 3; i < pixels.Length; i += 4)
                    if (pixels[i] != 0) return true;
                return false;
            }

            Assert.True(HasNonTransparentPixels(Render(0.005)));
            Assert.False(HasNonTransparentPixels(Render(0.02)));

            visible = false;
            Assert.False(HasNonTransparentPixels(Render(0.005)));
        });

    [Fact]
    public void IkigaiLayerRendersAfterBackgroundAndBeforeZones()
        => WorkspaceViewTests.OnSta(() =>
        {
            var drawOrder = new System.Collections.Generic.List<string>();
            var surface = new OverviewAnnotationSurface();
            surface.SetBackgroundLayer(new RecordingLayer("background", Brushes.Blue, drawOrder));
            surface.SetIkigaiLayer(new RecordingLayer("ikigai", Brushes.Lime, drawOrder));

            var zone = new ZoneView(Guid.NewGuid(), "Project", "#FF0000", new WorldRect { X = 20, Y = 20, W = 160, H = 160 });
            surface.Update(OverviewAnnotationSnapshot.Create([zone], 0, 0, 1.0,
                new(0, 0, 400, 300), null, false, showHints: false));
            surface.Measure(new Size(400, 300));
            surface.Arrange(new Rect(0, 0, 400, 300));
            surface.UpdateLayout();

            var bmp = new RenderTargetBitmap(400, 300, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(surface);
            var pixels = new byte[400 * 300 * 4];
            bmp.CopyPixels(pixels, 400 * 4, 0);

            Assert.Equal(["background", "ikigai"], drawOrder);

            // Empty canvas pixel: Ikigai (Lime) overwrote Background (Blue)
            int emptyPixel = (50 * 400 + 350) * 4;
            Assert.Equal(255, pixels[emptyPixel + 1]); // G
            Assert.Equal(0, pixels[emptyPixel + 0]);   // B

            // Zone border (Red) overwrote Ikigai (Lime) somewhere along row y=100
            bool foundRedBorder = false;
            for (int x = 0; x < 400; x++)
            {
                int p = (100 * 400 + x) * 4;
                if (pixels[p + 2] > 100) { foundRedBorder = true; break; }
            }
            Assert.True(foundRedBorder);
        });

    private sealed class RecordingLayer(string name, Brush brush, System.Collections.Generic.List<string> log) : IOverviewAnnotationLayer
    {
        public void Draw(DrawingContext dc, OverviewAnnotationContext context)
        {
            log.Add(name);
            dc.DrawRectangle(brush, null, new Rect(0, 0, context.Size.Width, context.Size.Height));
        }
    }

    [Fact]
    public void BeaconTooltipAndDragReadoutShowIkigaiCategoryWhenEnabled()
        => WorkspaceViewTests.OnSta(() =>
        {
            var zone = new ZoneView(Guid.NewGuid(), "Alpha", "#60A5FA", new WorldRect { X = -1000, Y = -1000, W = 2000, H = 2000 }, MemberCount: 3);
            var surface = new OverviewAnnotationSurface();

            byte[] Render(bool showIkigai, bool dragged)
            {
                var frame = OverviewAnnotationSnapshot.Create([zone], -80_000, -60_000, 0.005,
                    new(0, 0, 800, 600), null, false, showHints: false) with
                {
                    ShowIkigai = showIkigai,
                    HoveredBeaconZoneId = dragged ? null : zone.Id,
                    DraggedBeacon = dragged ? (zone.Id, zone.Bounds) : null,
                };
                surface.Update(frame);
                surface.Measure(new Size(800, 600));
                surface.Arrange(new Rect(0, 0, 800, 600));
                surface.UpdateLayout();
                var bmp = new RenderTargetBitmap(800, 600, 96, 96, PixelFormats.Pbgra32);
                bmp.Render(surface);
                var pixels = new byte[800 * 600 * 4];
                bmp.CopyPixels(pixels, 800 * 4, 0);
                return pixels;
            }

            var withoutIkigai = Render(showIkigai: false, dragged: false);
            var withIkigaiHover = Render(showIkigai: true, dragged: false);
            var withIkigaiDrag = Render(showIkigai: true, dragged: true);

            Assert.False(withoutIkigai.AsSpan().SequenceEqual(withIkigaiHover));
            Assert.True(withIkigaiHover.AsSpan().SequenceEqual(withIkigaiDrag));
        });

    [Fact]
    public void CanvasZoomControlsFormatsSubOnePercentWithOneDecimal()
    {
        using var controls = new CanvasZoomControls();
        var zoomField = typeof(CanvasZoomControls).GetField("_zoom", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var zoomButton = Assert.IsType<Button>(zoomField.GetValue(controls));

        controls.UpdateZoom(0.002);
        Assert.Equal("0.2%", zoomButton.Text);

        controls.UpdateZoom(0.005);
        Assert.Equal("0.5%", zoomButton.Text);

        controls.UpdateZoom(0.01);
        Assert.Equal("1%", zoomButton.Text);

        controls.UpdateZoom(1.0);
        Assert.Equal("100%", zoomButton.Text);
    }
}

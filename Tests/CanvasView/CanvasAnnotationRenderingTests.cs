using CanvasDesktop;
using CanvasDesktop.CanvasView;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CanvasDesktop.Tests;

[Collection("ShellViews")]
public class CanvasAnnotationRenderingTests
{
    [Fact]
    [Trait("Category","NativeRendering")]
    public void InlineEditorReceivesNativeTextInputFromTheFormsMessageLoop()
        => WorkspaceViewTests.OnSta(() =>
        {
            using var owner = new System.Windows.Forms.Form();
            owner.Show();
            var item = new CanvasAnnotation(Guid.NewGuid(),Guid.NewGuid(),AnnotationKind.Text,new(200,200),new(440,248));
            using var editor = new AnnotationTextEditor(item);
            editor.SetPlacement(new CanvasViewTransform(0,0,1,new(0,0,1920,1080)),new(0,0,1920,1080));
            editor.Show(owner); editor.Activate(); editor.Editor.Focus();
            System.Windows.Forms.Application.DoEvents();
            // Address the editor HWND directly so a foreground change elsewhere on the
            // shared desktop cannot send this test's keystrokes into another application.
            var handle = (Windows.Win32.Foundation.HWND)new System.Windows.Interop.WindowInteropHelper(editor).Handle;
            foreach (char character in "CATEGORY")
                Windows.Win32.PInvoke.PostMessage(handle,0x0102,(Windows.Win32.Foundation.WPARAM)(uint)character,0);
            System.Windows.Forms.Application.DoEvents();
            Assert.Equal("CATEGORY",editor.Editor.Text);
            bool? saved = null;
            editor.Finished += value => saved = value;
            editor.Complete(true);
            Assert.True(saved);
        });

    [Fact]
    public void ScaledTitlePreservesItsLineCountAndStillRendersWhenZoomedOut()
        => WorkspaceViewTests.OnSta(() =>
        {
            var title = new CanvasAnnotation(Guid.NewGuid(),Guid.NewGuid(),AnnotationKind.Text,
                new(50,50),new(290,98),Text:"MY PROJECTS",FontSize:18,CardFill:AnnotationCardFill.None);
            title = AnnotationVisual.FitText(title);
            var enlarged = AnnotationGeometry.Resize(title,2,new(title.Bounds.Width*24,title.Bounds.Height*24),false);
            enlarged = AnnotationVisual.FitText(enlarged);
            Assert.Equal(AnnotationTextLayout.Layout(title,title.Bounds.Width-16)/title.FontSize,
                AnnotationTextLayout.Layout(enlarged,enlarged.Bounds.Width-16)/enlarged.FontSize,3);
            var doc = new AnnotationDocument([enlarged]);
            var surface = new OverviewAnnotationSurface();
            surface.SetDrawingLayers([new CanvasAnnotationLayer(doc,new AnnotationCanvasTool(doc,()=>title.DesktopId),()=>title.DesktopId,()=>true)]);
            surface.Update(OverviewAnnotationSnapshot.Create([],0,0,.08,new(0,0,600,240),null,false,showHints:false));
            surface.Measure(new Size(600,240)); surface.Arrange(new Rect(0,0,600,240)); surface.UpdateLayout();
            var bitmap = new RenderTargetBitmap(600,240,96,96,PixelFormats.Pbgra32); bitmap.Render(surface);
            var pixels = new byte[600*240*4]; bitmap.CopyPixels(pixels,2400,0);
            Assert.True(Enumerable.Range(0,600*240).Count(i=>pixels[i*4+3]>100)>500);
        });

    [Fact]
    [Trait("Category","Desktop")]
    public void NotesBeyondTheScreenKeepTheCaretReachableWithoutShrinkingText()
        => WorkspaceViewTests.OnSta(() =>
        {
            var item = new CanvasAnnotation(Guid.NewGuid(),Guid.NewGuid(),AnnotationKind.Text,
                new(200,300),new(440,348),Text:"Start");
            using var editor = new AnnotationTextEditor(item);
            editor.SetPlacement(new CanvasViewTransform(0,0,1,new(0,0,1000,600)),new(0,0,1000,600));
            editor.Show(); System.Windows.Forms.Application.DoEvents();
            editor.Editor.Text = string.Join("\n",Enumerable.Repeat("Another line",80));
            editor.Editor.CaretIndex = editor.Editor.Text.Length;
            System.Windows.Forms.Application.DoEvents();
            var viewport = Assert.IsType<System.Windows.Controls.ScrollViewer>(editor.Content);
            viewport.UpdateLayout();
            Assert.True(viewport.VerticalOffset>0);
            Assert.True(editor.CurrentItem.Bounds.Height>editor.Height*VisualTreeHelper.GetDpi(editor).DpiScaleY);
            Assert.Equal(item.FontSize,editor.FontSize);
        });

    [Fact]
    public void SpatialGroupOutlinesGhostsAndProximityCircleRenderTogether()
        =>WorkspaceViewTests.OnSta(()=>
        {
            var desktop=Guid.NewGuid();var note=new CanvasAnnotation(Guid.NewGuid(),desktop,AnnotationKind.Text,new(180,160),new(440,310),Text:"Next steps\nReview selection\nGenerate a roadmap");
            var document=new AnnotationDocument([note]);var annotations=new AnnotationCanvasTool(document,()=>desktop);
            var project=new CanvasSelectionItem(new(CanvasItemKind.Project,Guid.NewGuid()),new(80,90,820,500),"Guardian");
            var item=new CanvasSelectionItem(new(CanvasItemKind.Annotation,note.Id),note.Bounds,note.Text);
            var window=new CanvasSelectionItem(new(CanvasItemKind.Window,Guid.NewGuid()),new(520,180,300,230),"Editor");
            CanvasSelectionItem[] items=[project,item,window];var selection=new CanvasSelection();selection.SwitchDesktop(desktop);selection.Pick(project.Key,items,false);
            var tool=new CanvasSelectionTool(selection,()=>items,_=>item.Key,()=>true);
            var view=new CanvasViewTransform(0,0,1,new(0,0,1100,750));
            tool.PointerDown(new(0,new(250,230),CanvasPointerButton.Left,CanvasModifiers.None,view));
            tool.PointerMove(new(0,new(330,290),CanvasPointerButton.Left,CanvasModifiers.None,view));
            var surface=new OverviewAnnotationSurface();
            surface.SetDrawingLayers([new CanvasAnnotationLayer(document,annotations,()=>desktop,()=>true),new SelectionAnnotationLayer(selection,()=>items,tool,()=> (new CanvasPoint(520,360),320),()=>true)]);
            var area=new ZoneView(project.Key.Id,"Guardian","#60A5FA",new WorldRect { X=80,Y=90,W=820,H=500 });
            surface.Update(OverviewAnnotationSnapshot.Create([area],0,0,1,new(0,0,1100,750),null,false,showHints:true)
                with { WindowStats = "Active: 3  ·  Minimized: 2 (auto: 1)", MinimizationStatus = "Auto-minimize: on" });
            surface.Measure(new Size(1100,750));surface.Arrange(new Rect(0,0,1100,750));surface.UpdateLayout();
            var bitmap=new RenderTargetBitmap(1100,750,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
            var pixels=new byte[1100*750*4];bitmap.CopyPixels(pixels,4400,0);Assert.Contains(pixels,b=>b!=0);
            if(Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") is {} workspace)
            {
                Directory.CreateDirectory(Path.Combine(workspace,"TestResults"));var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output=File.Create(Path.Combine(workspace,"TestResults","spatial-selection-preview.png"));encoder.Save(output);
            }
        });
    [Theory]
    [InlineData(AnnotationKind.Arrow)]
    [InlineData(AnnotationKind.Rectangle)]
    [InlineData(AnnotationKind.Ellipse)]
    [InlineData(AnnotationKind.Text)]
    public void DrawingLayerRendersEachKindAndFiltersOtherDesktops(AnnotationKind kind)
        =>WorkspaceViewTests.OnSta(()=>
        {
            var desktop=Guid.NewGuid();var current=desktop;
            var item=new CanvasAnnotation(Guid.NewGuid(),desktop,kind,new(50,60),new(200,160),"#FB7185",3,"Note");
            var doc=new AnnotationDocument([item]);var tool=new AnnotationCanvasTool(doc,()=>current);
            var surface=new OverviewAnnotationSurface();surface.SetDrawingLayers([new CanvasAnnotationLayer(doc,tool,()=>current,()=>true)]);
            surface.Update(OverviewAnnotationSnapshot.Create([],0,0,1,new(0,0,300,220),null,false,showHints:false));
            surface.Measure(new Size(300,220));surface.Arrange(new Rect(0,0,300,220));
            byte[] Render()
            {
                surface.InvalidateVisual();surface.UpdateLayout();var bitmap=new RenderTargetBitmap(300,220,96,96,PixelFormats.Pbgra32);
                bitmap.Render(surface);var bytes=new byte[300*220*4];bitmap.CopyPixels(bytes,1200,0);return bytes;
            }
            Assert.Contains(Render(),b=>b!=0);current=Guid.NewGuid();Assert.All(Render(),b=>Assert.Equal(0,b));
        });
    [Theory]
    [InlineData(AnnotationKind.Rectangle)]
    [InlineData(AnnotationKind.Ellipse)]
    public void ShapeLabelsAddVisibleTextWithinTheirGeometry(AnnotationKind kind)
        => WorkspaceViewTests.OnSta(() =>
        {
            var desktop = Guid.NewGuid();
            var item = new CanvasAnnotation(Guid.NewGuid(), desktop, kind, new(40,40), new(260,180), Text:"Finish");
            int Render(string text)
            {
                var document = new AnnotationDocument([item with { Text=text }]);
                var surface = new OverviewAnnotationSurface();
                surface.SetDrawingLayers([new CanvasAnnotationLayer(document, new AnnotationCanvasTool(document, () => desktop), () => desktop, () => true)]);
                surface.Update(OverviewAnnotationSnapshot.Create([],0,0,1,new(0,0,300,220),null,false,showHints:false));
                surface.Measure(new Size(300,220)); surface.Arrange(new Rect(0,0,300,220)); surface.UpdateLayout();
                var bitmap = new RenderTargetBitmap(300,220,96,96,PixelFormats.Pbgra32); bitmap.Render(surface);
                var pixels = new byte[300*220*4]; bitmap.CopyPixels(pixels,1200,0);
                return Enumerable.Range(0,300*220).Count(i => pixels[i*4+3]>0);
            }
            Assert.True(Render("Finish") > Render(""));
        });

    [Theory]
    [InlineData(AnnotationKind.Arrow)]
    [InlineData(AnnotationKind.Rectangle)]
    [InlineData(AnnotationKind.Ellipse)]
    [InlineData(AnnotationKind.Text)]
    public void WholeArtworkTracksCameraScaleAndPosition(AnnotationKind kind)
        => WorkspaceViewTests.OnSta(()=>
        {
            var desktop=Guid.NewGuid();
            var item=new CanvasAnnotation(Guid.NewGuid(),desktop,kind,new(50,60),new(250,180),Text:"Zoom with me");
            var document=new AnnotationDocument([item]);
            var surface=new OverviewAnnotationSurface();
            surface.SetDrawingLayers([new CanvasAnnotationLayer(document,new AnnotationCanvasTool(document,()=>desktop),()=>desktop,()=>true)]);
            surface.Measure(new Size(300,220));surface.Arrange(new Rect(0,0,300,220));
            (int Width,int Height,int Left) Extent(double x,double y,double zoom)
            {
                surface.Update(OverviewAnnotationSnapshot.Create([],x,y,zoom,new(0,0,300,220),null,false,showHints:false));
                surface.UpdateLayout();var bitmap=new RenderTargetBitmap(300,220,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
                var bytes=new byte[300*220*4];bitmap.CopyPixels(bytes,1200,0);
                var points=Enumerable.Range(0,300*220).Where(i=>bytes[i*4+3]>0).ToArray();
                return (points.Max(i=>i%300)-points.Min(i=>i%300)+1,points.Max(i=>i/300)-points.Min(i=>i/300)+1,points.Min(i=>i%300));
            }
            var full=Extent(0,0,1);var small=Extent(0,0,.5);var panned=Extent(20,0,.5);
            Assert.InRange(small.Width,full.Width*.45,full.Width*.55);
            Assert.InRange(small.Height,full.Height*.45,full.Height*.55);
            double expectedShift=10/VisualTreeHelper.GetDpi(surface).DpiScaleX;
            Assert.InRange(small.Left-panned.Left,expectedShift-1,expectedShift+1);
        });

    [Fact]
    [Trait("Category","Desktop")]
    public void InlineEditorKeepsCanvasWidthAndZoomWhileTextGrows()
        => WorkspaceViewTests.OnSta(() =>
        {
            var item = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
                new(100,120), new(340,240), Text:"A title");
            using var editor = new AnnotationTextEditor(item);
            editor.SetPlacement(new CanvasViewTransform(20,40,.75,new(0,0,1920,1080)), new(0,0,1920,1080));
            editor.Show(); System.Windows.Forms.Application.DoEvents();
            var root = (FrameworkElement)editor.Content;
            root.UpdateLayout();
            Assert.Equal(WindowStyle.None, editor.WindowStyle);
            Assert.Equal(ResizeMode.NoResize, editor.ResizeMode);
            Assert.Equal(AnnotationVisual.TextBounds(item).Width, editor.Editor.ActualWidth);
            double initialHeight = editor.CurrentItem.Bounds.Height;
            editor.Editor.Text = string.Join("\n", Enumerable.Repeat("Text grows as I type and wraps within this width.", 12));
            System.Windows.Forms.Application.DoEvents(); root.UpdateLayout();
            Assert.True(editor.CurrentItem.Bounds.Height > initialHeight);
            Assert.Equal(item.Bounds.Width, editor.CurrentItem.Bounds.Width);
            Assert.Equal(item.A, editor.CurrentItem.A);
            Assert.Equal(item.Bounds.Width * .75, editor.Width * VisualTreeHelper.GetDpi(editor).DpiScaleX, 1);
            var last = editor.Editor.GetRectFromCharacterIndex(editor.Editor.Text.Length);
            Assert.True(last.Bottom <= editor.Editor.ActualHeight + 1);
            if (Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") is {} workspace)
            {
                Directory.CreateDirectory(Path.Combine(workspace,"TestResults"));
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth),(int)Math.Ceiling(root.ActualHeight),96,96,PixelFormats.Pbgra32);
                bitmap.Render(root); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create(Path.Combine(workspace,"TestResults","annotation-editor-preview.png")); encoder.Save(output);
            }
        });

    [Theory]
    [InlineData("A larger title")]
    [InlineData("First line\nSecond line\n")]
    [InlineData("LongWordWithoutSpacesLongWordWithoutSpacesLongWordWithoutSpaces")]
    [InlineData("\u0633\u0644\u0627\u0645 \U0001F338\nUnicode text")]
    [Trait("Category","Desktop")]
    public void TextAndFontChangesNeverHideTheLastLine(string text)
        => WorkspaceViewTests.OnSta(() =>
        {
            var item = new CanvasAnnotation(Guid.NewGuid(),Guid.NewGuid(),AnnotationKind.Text,
                new(50,60),new(290,108),Text:text,FontSize:24);
            using var editor = new AnnotationTextEditor(item);
            editor.Show(); System.Windows.Forms.Application.DoEvents();
            double height = editor.CurrentItem.Bounds.Height;
            editor.FontSize = 72;
            System.Windows.Forms.Application.DoEvents(); ((FrameworkElement)editor.Content).UpdateLayout();
            Assert.Equal(72,editor.Editor.FontSize);
            Assert.Equal(item.Bounds.Width,editor.CurrentItem.Bounds.Width);
            Assert.True(editor.CurrentItem.Bounds.Height >= height);
            Assert.True(editor.Editor.GetRectFromCharacterIndex(text.Length).Bottom <= editor.Editor.ActualHeight + 1, $"Last line: {editor.Editor.GetRectFromCharacterIndex(text.Length)}, editor height: {editor.Editor.ActualHeight}, lines: {editor.Editor.LineCount}, extent: {editor.Editor.ExtentHeight}, viewport: {editor.Editor.ViewportHeight}");
            editor.SetFontSize(1); Assert.Equal(AnnotationDocument.MinimumFontSize,editor.FontSize);
            editor.SetFontSize(AnnotationDocument.MaximumFontSize+1000); Assert.Equal(AnnotationDocument.MaximumFontSize,editor.FontSize);
        });

    [Fact]
    public void TextStyleControlsChangeRenderedArtwork()
        => WorkspaceViewTests.OnSta(() =>
        {
            var desktop=Guid.NewGuid();
            var item=new CanvasAnnotation(Guid.NewGuid(),desktop,AnnotationKind.Text,new(20,20),new(340,240),Text:"Style me",FontSize:28);
            var surface=new OverviewAnnotationSurface();
            var dpi=VisualTreeHelper.GetDpi(surface);
            byte[] Render(CanvasAnnotation candidate)
            {
                var document=new AnnotationDocument([candidate]);
                surface.SetDrawingLayers([new CanvasAnnotationLayer(document,new AnnotationCanvasTool(document,()=>desktop),()=>desktop,()=>true)]);
                surface.Update(OverviewAnnotationSnapshot.Create([],0,0,1,new(0,0,360,260),null,false,showHints:false));
                surface.Measure(new Size(360,260));surface.Arrange(new Rect(0,0,360,260));surface.UpdateLayout();
                var bitmap=new RenderTargetBitmap(360,260,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
                var pixels=new byte[360*260*4];bitmap.CopyPixels(pixels,1440,0);return pixels;
            }
            static int Gold(byte[] pixels,int fromX,int toX)
                =>Enumerable.Range(0,360*260).Count(i=> { int x=i%360; return x>=fromX && x<toX && pixels[i*4+2]>200 && pixels[i*4+1]>140; });
            var left=Render(item with { TextAlign=AnnotationTextAlign.Left });
            var right=Render(item with { TextAlign=AnnotationTextAlign.Right });
            int midpoint=(int)Math.Round(180/dpi.DpiScaleX);
            Assert.True(Gold(left,0,midpoint)>Gold(left,midpoint,360));
            Assert.True(Gold(right,midpoint,360)>Gold(right,0,midpoint));
            var normal=Render(item);
            var bold=Render(item with { Emphasis=AnnotationTextEmphasis.Bold });
            Assert.True(Gold(bold,0,360)>Gold(normal,0,360));
            static int Alpha(byte[] pixels,int x,int y)=>pixels[(y*360+x)*4+3];
            int sampleX=(int)(60/dpi.DpiScaleX),sampleY=(int)(210/dpi.DpiScaleY);
            Assert.True(Alpha(Render(item),sampleX,sampleY)>200);
            Assert.Equal(42,Alpha(Render(item with { CardFill=AnnotationCardFill.Tinted }),sampleX,sampleY));
            Assert.Equal(0,Alpha(Render(item with { CardFill=AnnotationCardFill.None }),sampleX,sampleY));
        });

    [Fact]
    [Trait("Category","Desktop")]
    public void EditorExposesStyleControlsAndKeepsKeyboardShortcutsConsistent()
        => WorkspaceViewTests.OnSta(() =>
        {
            var item=new CanvasAnnotation(Guid.NewGuid(),Guid.NewGuid(),AnnotationKind.Text,new(20,20),new(340,240),
                Text:"Style me",FontSize:24,TextAlign:AnnotationTextAlign.Center,
                Emphasis:AnnotationTextEmphasis.BoldItalic,CardFill:AnnotationCardFill.Tinted);
            using var editor=new AnnotationTextEditor(item);
            editor.Show();System.Windows.Forms.Application.DoEvents();
            Assert.Equal(AnnotationTextAlign.Center,editor.TextAlign);
            Assert.Equal(AnnotationTextEmphasis.BoldItalic,editor.Emphasis);
            Assert.Equal(AnnotationCardFill.Tinted,editor.CardFill);
            Assert.Equal(3,editor.Stroke);
            Assert.Equal(System.Windows.TextAlignment.Center,editor.Editor.TextAlignment);
            Assert.Equal(FontWeights.Bold,editor.Editor.FontWeight);
            Assert.Equal(FontStyles.Italic,editor.Editor.FontStyle);
            editor.SetTextAlign(AnnotationTextAlign.Right);
            Assert.Equal(System.Windows.TextAlignment.Right,editor.Editor.TextAlignment);
            editor.SetEmphasis(AnnotationTextEmphasis.Bold);
            Assert.Equal(FontWeights.Bold,editor.Editor.FontWeight);
            Assert.Equal(FontStyles.Normal,editor.Editor.FontStyle);
            editor.ToggleBold();Assert.Equal(AnnotationTextEmphasis.Normal,editor.Emphasis);
            editor.ToggleItalic();Assert.Equal(AnnotationTextEmphasis.Italic,editor.Emphasis);
            editor.ToggleBold();Assert.Equal(AnnotationTextEmphasis.BoldItalic,editor.Emphasis);
            editor.SetCardFill(AnnotationCardFill.None);Assert.Equal(AnnotationCardFill.None,editor.CardFill);
            editor.SetStroke(20);Assert.Equal(20,editor.Stroke);Assert.Equal(20,editor.CurrentItem.Stroke);
            Assert.Throws<ArgumentException>(()=>editor.SetStroke(0));
            Assert.Throws<ArgumentException>(()=>editor.SetStroke(AnnotationDocument.MaximumStroke+1));
            Assert.Throws<ArgumentException>(()=>editor.SetTextAlign((AnnotationTextAlign)99));
            Assert.Throws<ArgumentException>(()=>editor.SetEmphasis((AnnotationTextEmphasis)99));
            Assert.Throws<ArgumentException>(()=>editor.SetCardFill((AnnotationCardFill)99));
        });

    [Fact]
    public void LargerTextSizeDrawsMoreCardPixels()
        => WorkspaceViewTests.OnSta(()=>
        {
            var desktop=Guid.NewGuid();
            var item=new CanvasAnnotation(Guid.NewGuid(),desktop,AnnotationKind.Text,new(20,20),new(300,180),Text:"Scale me");
            int Render(double fontSize)
            {
                var document=new AnnotationDocument([item with { FontSize=fontSize }]);
                var surface=new OverviewAnnotationSurface();
                surface.SetDrawingLayers([new CanvasAnnotationLayer(document,new AnnotationCanvasTool(document,()=>desktop),()=>desktop,()=>true)]);
                surface.Update(OverviewAnnotationSnapshot.Create([],0,0,1,new(0,0,340,220),null,false,showHints:false));
                surface.Measure(new Size(340,220));surface.Arrange(new Rect(0,0,340,220));surface.UpdateLayout();
                var bitmap=new RenderTargetBitmap(340,220,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
                var pixels=new byte[340*220*4];bitmap.CopyPixels(pixels,1360,0);
                return Enumerable.Range(0,340*220).Count(i=>pixels[i*4+2]>200 && pixels[i*4+1]>140);
            }
            Assert.True(Render(40)>Render(10));
        });

    [Theory]
    [InlineData(AnnotationKind.Text, 18, 1.0, 200, 100, "Full")]
    [InlineData(AnnotationKind.Text, 18, 0.30, 60, 30, "Full")]
    [InlineData(AnnotationKind.Text, 18, 0.20, 40, 20, "Simplified")]
    [InlineData(AnnotationKind.Text, 200, 0.05, 100, 40, "Full")]
    [InlineData(AnnotationKind.Text, 18, 0.02, 5, 3, "Micro")]
    [InlineData(AnnotationKind.Arrow, 18, 0.02, 5, 3, "Simplified")]
    public void LodLevelUsesProjectedFontSizeAndProjectedCardBounds(
        AnnotationKind kind, double fontSize, double zoom, double projW, double projH, string expected)
    {
        var item = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), kind, new(0, 0), new(200, 100), Text: "Title", FontSize: fontSize);
        Assert.Equal(expected, CanvasAnnotationLayer.GetLodLevel(item, zoom, new Rect(0, 0, projW, projH)).ToString());
    }

    [Theory]
    [InlineData(0.15, "Simplified")]
    [InlineData(0.25, "HeadingsOnly")]
    [InlineData(0.50, "Full")]
    [InlineData(4.0 / 18.0, "HeadingsOnly")]
    [InlineData(6.5 / 18.0, "Full")]
    public void MultilineTextUsesHeadingDetailAtIntermediateZoom(double zoom, string expected)
    {
        var item = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
            new(0, 0), new(400, 200), Text: "# Heading\nBody text\nAnother line", FontSize: 18);
        Assert.Equal(expected, CanvasAnnotationLayer.GetLodLevel(item, zoom, new Rect(0, 0, 400 * zoom, 200 * zoom)).ToString());
    }

    [Fact]
    public void HeadingDetailDrawsHeadingAndBarsInsteadOfFullBody()
        => WorkspaceViewTests.OnSta(() =>
        {
            var item = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Text,
                new(0, 0), new(300, 180), Text: "\n# Heading\nFirst body line\nSecond body line", FontSize: 18);
            byte[] Render(CanvasAnnotation candidate, AnnotationTextDetail detail, bool drawText = true)
            {
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen()) AnnotationVisual.Draw(dc, candidate, 1, drawText, detail);
                var bitmap = new RenderTargetBitmap(320, 200, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                var pixels = new byte[320 * 200 * 4];
                bitmap.CopyPixels(pixels, 320 * 4, 0);
                return pixels;
            }
            var heading = Render(item, AnnotationTextDetail.HeadingsOnly);
            Assert.False(heading.SequenceEqual(Render(item, AnnotationTextDetail.Full)));
            Assert.False(heading.SequenceEqual(Render(item, AnnotationTextDetail.None)));
            Assert.True(heading.SequenceEqual(Render(item with { Text = "Heading\nFirst body line\nSecond body line" }, AnnotationTextDetail.HeadingsOnly)));
            Assert.True(Render(item, AnnotationTextDetail.None).SequenceEqual(Render(item, AnnotationTextDetail.HeadingsOnly, false)));
        });

    [Fact]
    public void DistantZoomSkipsSmallCardTextWhileKeepingLargeTitleTextAndCrispBorder()
        => WorkspaceViewTests.OnSta(() =>
        {
            var surface = new OverviewAnnotationSurface();
            Assert.Equal(TextFormattingMode.Ideal, TextOptions.GetTextFormattingMode(surface));
            Assert.Equal(TextHintingMode.Animated, TextOptions.GetTextHintingMode(surface));

            var desktop = Guid.NewGuid();
            int RenderGoldPixels(CanvasAnnotation candidate, double zoom)
            {
                var doc = new AnnotationDocument([candidate]);
                surface.SetDrawingLayers([new CanvasAnnotationLayer(doc, new AnnotationCanvasTool(doc, () => desktop), () => desktop, () => true)]);
                surface.Update(OverviewAnnotationSnapshot.Create([], 0, 0, zoom, new(0, 0, 400, 240), null, false, showHints: false));
                surface.Measure(new Size(400, 240));
                surface.Arrange(new Rect(0, 0, 400, 240));
                surface.UpdateLayout();
                var bitmap = new RenderTargetBitmap(400, 240, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(surface);
                var pixels = new byte[400 * 240 * 4];
                bitmap.CopyPixels(pixels, 1600, 0);
                return Enumerable.Range(0, 400 * 240).Count(i => pixels[i * 4 + 2] > 180 && pixels[i * 4 + 1] > 120);
            }

            // 18pt note at 0.15 zoom -> projected font 2.7 DIPs (< 5.0): text is skipped, so different text lengths render identically.
            var smallShort = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
                new(100, 100), new(900, 500), Text: "A", FontSize: 18);
            var smallLong = smallShort with { Text = "Small note text\nSecond line of text\nThird line of text" };
            Assert.Equal(RenderGoldPixels(smallShort, 0.15), RenderGoldPixels(smallLong, 0.15));

            // 120pt title at 0.15 zoom -> projected font 18 DIPs (>= 5.0): text still renders.
            var bigTitle = smallShort with { FontSize = 120, Text = "BIG TITLE" };
            Assert.True(RenderGoldPixels(bigTitle, 0.15) > RenderGoldPixels(smallShort, 0.15));

            // Above the 2% title-only threshold, a 3000x1600 card with Stroke=3 keeps a crisp border.
            var largeCard = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
                new(500, 500), new(3500, 2100), Text: "Border check", Stroke: 3);
            Assert.True(RenderGoldPixels(largeCard, 0.025) > 40);
        });

    [Fact]
    public void CenteredZoneTitleSuppressesLargeCardText()
        => WorkspaceViewTests.OnSta(() =>
        {
            const double zoom = 0.05;
            var desktop = Guid.NewGuid();
            var card = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
                new(200, 200), new(1800, 800), Text: "A", FontSize: 120);
            var zone = new ZoneView(Guid.NewGuid(), "Project", "#FFFFFF",
                new WorldRect { X = 0, Y = 0, W = 2000, H = 1200 });
            var view = new CanvasViewTransform(0, 0, zoom, new(0, 0, 160, 120));
            var presentation = ZoneLabelLayout.GetPresentation(zone.Bounds, view)!.Value;
            Assert.Equal(1.0, presentation.CenterProgress);
            Assert.Equal(1.0, presentation.TitleOpacity);

            int Render(string text, IReadOnlyList<ZoneView> zones)
            {
                var document = new AnnotationDocument([card with { Text = text }]);
                var layer = new CanvasAnnotationLayer(document, new AnnotationCanvasTool(document, () => desktop), () => desktop, () => true);
                var frame = OverviewAnnotationSnapshot.Create(zones, 0, 0, zoom, new(0, 0, 160, 120), null, false, showHints: false);
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    layer.Draw(dc, new OverviewAnnotationContext(frame, view, new DpiScale(1, 1), new Size(160, 120)));
                var bitmap = new RenderTargetBitmap(160, 120, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(visual);
                var pixels = new byte[160 * 120 * 4];
                bitmap.CopyPixels(pixels, 160 * 4, 0);
                return Enumerable.Range(0, 160 * 120).Count(i => pixels[i * 4 + 2] > 180 && pixels[i * 4 + 1] > 120);
            }

            Assert.Equal(Render("A", [zone]), Render("GIANT TITLE", [zone]));
            Assert.True(Render("GIANT TITLE", []) > Render("A", []));
            var elsewhere = zone with { Bounds = new WorldRect { X = 2100, Y = 0, W = 2000, H = 1200 } };
            Assert.True(Render("GIANT TITLE", [elsewhere]) > Render("A", [elsewhere]));
        });

    [Theory]
    [InlineData(ConnectorRouting.Straight)]
    [InlineData(ConnectorRouting.Curved)]
    public void DistantArrowKeepsVisibleStroke(ConnectorRouting routing)
        => WorkspaceViewTests.OnSta(() =>
        {
            var desktop = Guid.NewGuid();
            var arrow = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Arrow,
                new(1000, 1000), new(12000, 8000), Color: "#FFFFFF", Stroke: 3) with { Routing = routing };
            Assert.True(RenderDistantArrow(arrow, [], 0.03) > 100);
        });

    [Fact]
    public void CenteredZoneTitleRendersAboveOpaqueCardInCompositedSurface()
        => WorkspaceViewTests.OnSta(() =>
        {
            const double zoom = 0.05;
            var desktop = Guid.NewGuid();
            var card = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Rectangle,
                new(100, 100), new(1900, 1100), CardFill: AnnotationCardFill.Solid);
            var zone = new ZoneView(Guid.NewGuid(), "Project Atlas", "#FFFFFF",
                new WorldRect { X = 0, Y = 0, W = 2000, H = 1200 });
            var document = new AnnotationDocument([card]);
            var surface = new OverviewAnnotationSurface();
            surface.SetDrawingLayers([new CanvasAnnotationLayer(document, new AnnotationCanvasTool(document, () => desktop),
                () => desktop, () => true)]);
            surface.Update(OverviewAnnotationSnapshot.Create([zone], 0, 0, zoom, new(0, 0, 160, 120),
                null, false, showHints: false));
            surface.Measure(new Size(160, 120));
            surface.Arrange(new Rect(0, 0, 160, 120));
            surface.UpdateLayout();
            var bitmap = new RenderTargetBitmap(160, 120, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);

            var titleInterior = new byte[60 * 16 * 4];
            bitmap.CopyPixels(new Int32Rect(20, 22, 60, 16), titleInterior, 60 * 4, 0);
            Assert.Contains(Enumerable.Range(0, 60 * 16),
                i => titleInterior[i * 4] > 170 && titleInterior[i * 4 + 1] > 170 && titleInterior[i * 4 + 2] > 170);
        });

    [Theory]
    [InlineData(0.30, 1.00, true)]
    [InlineData(0.30, 1.25, false)]
    [InlineData(0.36, 1.25, true)]
    public void MinimumStrokeArrowShowsLabelAtReadableDipSize(double zoom, double dpi, bool labelVisible)
        => WorkspaceViewTests.OnSta(() =>
        {
            var arrow = new CanvasAnnotation(Guid.NewGuid(), Guid.NewGuid(), AnnotationKind.Arrow,
                new(40, 220), new(480, 220), Text: "Finish", Color: "#FFFFFF", Stroke: 3, FontSize: 18);
            int labeled = RenderDistantArrow(arrow, [], zoom, dpi);
            int unlabeled = RenderDistantArrow(arrow with { Text = "" }, [], zoom, dpi);
            if (labelVisible) Assert.True(labeled > unlabeled);
            else Assert.Equal(unlabeled, labeled);
        });

    [Fact]
    public void MicroBeaconCullsOnlyArrowsWithinTheSameZone()
        => WorkspaceViewTests.OnSta(() =>
        {
            var desktop = Guid.NewGuid();
            var zones = new[]
            {
                new ZoneView(Guid.NewGuid(), "A", "#FFFFFF", new WorldRect { X = 100, Y = 100, W = 600, H = 600 }),
                new ZoneView(Guid.NewGuid(), "B", "#FFFFFF", new WorldRect { X = 1000, Y = 700, W = 600, H = 600 })
            };
            var arrow = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Arrow,
                new(150, 150), new(500, 500), Color: "#FFFFFF", Stroke: 3);
            Assert.Equal(0, RenderDistantArrow(arrow, zones, 0.06));
            Assert.True(RenderDistantArrow(arrow with { B = new(1550, 1250) }, zones, 0.06) > 100);
        });

    [Fact]
    public void TitleOnlyZoomHidesCanvasCardsAndDrawingLayers()
        => WorkspaceViewTests.OnSta(() =>
        {
            var desktop = Guid.NewGuid();
            var card = new CanvasAnnotation(Guid.NewGuid(), desktop, AnnotationKind.Text,
                new(500, 500), new(9500, 4500), Text: "Note", FontSize: 120);
            var document = new AnnotationDocument([card]);
            var layer = new CanvasAnnotationLayer(document, new AnnotationCanvasTool(document, () => desktop),
                () => desktop, () => true);
            var zone = new ZoneView(Guid.NewGuid(), "Project Atlas", "#60A5FA",
                new WorldRect { X = 0, Y = 0, W = 20000, H = 12000 }, MemberCount: 1);
            var placeholder = new PlaceholderAnnotation((IntPtr)1, "Window",
                new WorldRect { X = 500, Y = 500, W = 4000, H = 3000 },
                Opacity: 1, IsActiveWindow: true);
            var surface = new OverviewAnnotationSurface();

            byte[] Render(bool withLayer, double zoom)
            {
                surface.SetDrawingLayers(withLayer ? [layer] : []);
                surface.Update(OverviewAnnotationSnapshot.Create([zone], 0, 0, zoom,
                    new(0, 0, 400, 240), null, false, placeholders: [placeholder], showHints: false));
                surface.Measure(new Size(400, 240));
                surface.Arrange(new Rect(0, 0, 400, 240));
                surface.UpdateLayout();
                var bitmap = new RenderTargetBitmap(400, 240, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(surface);
                var pixels = new byte[400 * 240 * 4];
                bitmap.CopyPixels(pixels, 1600, 0);
                return pixels;
            }

            var titleOnlyWithLayer = Render(true, 0.02);
            var titleOnlyWithoutLayer = Render(false, 0.02);
            Assert.Equal(titleOnlyWithoutLayer, titleOnlyWithLayer);
            Assert.False(surface.HasAnimatedFrameContent);

            Assert.False(Render(true, 0.03).AsSpan().SequenceEqual(Render(false, 0.03)));
            Assert.True(surface.HasAnimatedFrameContent);
        });

    private static int RenderDistantArrow(CanvasAnnotation arrow, IReadOnlyList<ZoneView> zones,
        double zoom = 0.025, double dpi = 1)
    {
        var document = new AnnotationDocument([arrow]);
        var layer = new CanvasAnnotationLayer(document, new AnnotationCanvasTool(document, () => arrow.DesktopId),
            () => arrow.DesktopId, () => true);
        var frame = OverviewAnnotationSnapshot.Create(zones, 0, 0, zoom, new(0, 0, 160, 120), null, false, showHints: false);
        var view = new CanvasViewTransform(0, 0, zoom, new(0, 0, 160, 120), dpi, dpi);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            layer.Draw(dc, new OverviewAnnotationContext(frame, view, new DpiScale(dpi, dpi), new Size(160, 120)));
        var bitmap = new RenderTargetBitmap(160, 120, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[160 * 120 * 4];
        bitmap.CopyPixels(pixels, 160 * 4, 0);
        return Enumerable.Range(0, 160 * 120).Count(i => pixels[i * 4 + 3] > 32);
    }

}

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using System.Windows.Media.Imaging;

namespace CanvasDesktop.Workspace;

/// <summary>Card artwork, independent of workspace actions and native placement.</summary>
internal sealed class PlaceholderArtwork : Control
{
    private Bitmap? _symbol;
    private BitmapSource? _overviewLogo;
    private string? _symbolKey;

    public PlaceholderArtwork()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.SupportsTransparentBackColor |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.FromArgb(28, 34, 46);
        ForeColor = Color.WhiteSmoke;
        AccessibleRole = AccessibleRole.StaticText;
        WebLogoService.Default.ArtworkResolved += OnArtworkResolved;
    }

    private void OnArtworkResolved(string key)
    {
        if (_symbolKey != key || IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => OnArtworkResolved(key))); } catch { }
            return;
        }
        if (PlaceholderArtworkCache.Default.TryGet(key, out var artwork) && artwork != null)
        {
            _symbol = artwork.Symbol;
            _overviewLogo = artwork.OverviewLogo;
            Invalidate();
        }
    }

    public void UpdateItem(WorkspaceItemView item)
    {
        Text = item.Title;
        AccessibleName = item.Title;
        string key = PlaceholderArtworkCache.GetCacheKey(item);
        if (_symbolKey != key)
        {
            _symbolKey = key;
            var artwork = PlaceholderArtworkCache.Default.GetArtwork(item);
            _symbol = artwork.Symbol;
            _overviewLogo = artwork.OverviewLogo;
        }
        Invalidate();
    }

    /// <summary>One immutable icon reused at every distant-card size; null means extraction failed.</summary>
    internal BitmapSource? OverviewLogo => _overviewLogo;

    /// <summary>Shared artwork for canvas cards and drawer entries. The caller owns the bitmap.</summary>
    internal static Bitmap? LoadSymbol(WorkspaceItemView item)
    {
        if (item.IsFolder)
        {
            var symbol = new Bitmap(256, 256, PixelFormat.Format32bppPArgb);
            using var graphics = Graphics.FromImage(symbol);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            DrawFolder(graphics, new RectangleF(0, 0, 256, 256));
            return symbol;
        }
        try
        {
            if (File.Exists(item.ExecutablePath))
            {
                // Keep the large resource for crisp artwork at every canvas scale.
                using var icon = Icon.ExtractIcon(item.ExecutablePath, 0, 256);
                return icon?.ToBitmap();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception or
            System.Runtime.InteropServices.ExternalException)
        { /* Missing/unreadable icons must never prevent a saved place opening. */ }
        return null;
    }

    // The close-up icon and its title form one centred group. All dimensions
    // are native pixels here; the overview projects these same bounds to DIPs.
    internal RectangleF IconBounds => ContentBounds().Icon;

    private (RectangleF Icon, RectangleF Title) ContentBounds()
    {
        float dpi = DeviceDpi / 96f;
        var area = new RectangleF(4 * dpi, 4 * dpi, Math.Max(1, Width - 8 * dpi), Math.Max(1, Height - 8 * dpi));
        if (_symbol == null) return (RectangleF.Empty, area);
        float edge = Math.Min(96 * dpi, Math.Min(area.Width, area.Height * .4f));
        float gap = Math.Min(16 * dpi, area.Height * .06f);
        float titleHeight = Math.Min(84 * dpi, Math.Max(1, area.Height - edge - gap));
        float top = area.Y + (area.Height - edge - gap - titleHeight) / 2;
        return (new RectangleF(area.X + (area.Width - edge) / 2, top, edge, edge),
            new RectangleF(area.X, top + edge + gap, area.Width, titleHeight));
    }

    internal static BitmapSource CreateOverviewLogo(Bitmap source)
    {
        const int size = 128;
        using var thumbnail = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(thumbnail))
        {
            graphics.Clear(Color.Transparent);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            float scale = Math.Min((float)size / source.Width, (float)size / source.Height);
            float width = source.Width * scale, height = source.Height * scale;
            graphics.DrawImage(source, new RectangleF((size - width) / 2, (size - height) / 2, width, height));
        }
        var rect = new Rectangle(0, 0, thumbnail.Width, thumbnail.Height);
        var bits = thumbnail.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var image = BitmapSource.Create(size, size, 96, 96, System.Windows.Media.PixelFormats.Pbgra32,
                null, bits.Scan0, checked(bits.Stride * size), bits.Stride);
            image.Freeze();
            return image;
        }
        finally { thumbnail.UnlockBits(bits); }
    }

    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }

    private void DrawIcon(Graphics graphics, RectangleF bounds)
    {
        var sym = _symbol;
        if (sym == null || bounds.Width <= 0 || bounds.Height <= 0) return;
        try
        {
            float scale = Math.Min(bounds.Width / sym.Width, bounds.Height / sym.Height);
            float width = sym.Width * scale, height = sym.Height * scale;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(sym, new RectangleF(bounds.X + (bounds.Width - width) / 2,
                bounds.Y + (bounds.Height - height) / 2, width, height));
        }
        catch (ArgumentException)
        {
            // Defensive against GDI handle disposal during asynchronous transitions
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        DrawIcon(e.Graphics, IconBounds);
        DrawForeground(e.Graphics);
    }

    internal void DrawForeground(Graphics g, bool transparent = false)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = transparent ? System.Drawing.Text.TextRenderingHint.AntiAliasGridFit
            : System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        float dpi = DeviceDpi / 96f;
        var titleRect = ContentBounds().Title;
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisWord, FormatFlags = StringFormatFlags.LineLimit };
        float fontSize = Math.Min((_symbol == null ? 84 : 32) * dpi, titleRect.Height * .65f);
        float minimum = Math.Min(20 * dpi, titleRect.Height * .5f);
        fontSize = Math.Max(minimum, fontSize);
        while (fontSize > minimum)
        {
            using var candidate = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
            var measured = g.MeasureString(Text, candidate, new SizeF(titleRect.Width, 10000), format);
            if (measured.Height <= titleRect.Height) break;
            fontSize = Math.Max(minimum, fontSize - 2 * dpi);
        }
        using var titleFont = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
        using var titleBrush = new SolidBrush(ForeColor);
        DrawBackedText(g, Text, titleFont, titleBrush, titleRect, format, dpi);
    }

    internal static void DrawBackedText(Graphics graphics, string text, Font font, Brush brush,
        RectangleF area, StringFormat format, float dpi)
    {
        var measured = graphics.MeasureString(text, font, area.Size, format);
        float width = Math.Min(area.Width, measured.Width + 8 * dpi);
        float height = Math.Min(area.Height, measured.Height + 4 * dpi);
        var backing = new RectangleF(area.X + (area.Width - width) / 2,
            format.LineAlignment == StringAlignment.Center ? area.Y + (area.Height - height) / 2 : area.Y,
            width, height);
        using var background = new SolidBrush(Color.FromArgb(224, 10, 16, 25));
        graphics.FillRectangle(background, backing);
        graphics.DrawString(text, font, brush, area, format);
    }

    internal static float CalculateCardTitleFontSize(string text, float cardWidth, float cardHeight)
    {
        float artworkWidth = Math.Max(40, cardWidth - 36);
        float artworkHeight = Math.Max(40, cardHeight - 128);
        var titleRect = new RectangleF(4, 4, Math.Max(1, artworkWidth - 8), Math.Max(1, artworkHeight - 8));
        float fontSize = Math.Min(84, titleRect.Height * .65f);
        float minimum = 20;
        fontSize = Math.Max(minimum, fontSize);
        while (fontSize > minimum)
        {
            float charsPerLine = Math.Max(1, titleRect.Width / (fontSize * 0.58f));
            int lines = (int)Math.Ceiling(Math.Max(1, text.Length) / charsPerLine);
            float neededHeight = lines * fontSize * 1.25f;
            if (neededHeight <= titleRect.Height) break;
            fontSize = Math.Max(minimum, fontSize - 2);
        }
        return fontSize;
    }

    private static void DrawFolder(Graphics g, RectangleF r)
    {
        // Folder artwork is available even when the saved folder is unavailable.
        using var back = new SolidBrush(Color.FromArgb(255, 191, 62));
        using var front = new SolidBrush(Color.FromArgb(255, 207, 86));
        using var path = new GraphicsPath();
        path.AddPolygon(new[] { new PointF(r.X, r.Y),
            new PointF(r.X + r.Width * .38f, r.Y),
            new PointF(r.X + r.Width * .48f, r.Y + r.Height * .19f),
            new PointF(r.Right, r.Y + r.Height * .19f), new PointF(r.Right, r.Bottom),
            new PointF(r.X, r.Bottom) });
        g.FillPath(back, path);
        g.FillRectangle(front, r.X, r.Y + r.Height * .31f, r.Width, r.Height * .69f);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            WebLogoService.Default.ArtworkResolved -= OnArtworkResolved;
            _symbol = null;
            _overviewLogo = null;
        }
        base.Dispose(disposing);
    }
}

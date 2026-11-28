using System.Runtime.InteropServices;
#if WINDOWS
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
#endif

namespace PhoneBox.Agent;

#if WINDOWS

/// <summary>
/// Encodes captured BGRA32 monitor frames (and diagnostic test patterns) to JPEG bytes using GDI+.
/// </summary>
internal static class DisplayEncoder
{
    private static readonly ImageCodecInfo? JpegCodec =
        ImageCodecInfo.GetImageEncoders().FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public static byte[] EncodeBgraToJpeg(byte[] bgra, int width, int height, int quality, int? cursorX = null, int? cursorY = null)
    {
        var q = Math.Clamp(quality, 20, 95);
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        var rect = new Rectangle(0, 0, width, height);
        var data = bmp.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            var srcRowBytes = width * 4;
            for (var y = 0; y < height; y++)
            {
                Marshal.Copy(bgra, y * srcRowBytes, data.Scan0 + y * data.Stride, srcRowBytes);
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        if (cursorX is { } cx && cursorY is { } cy && cx >= 0 && cy >= 0 && cx < width && cy < height)
        {
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            DrawCursor(g, cx, cy);
        }

        return EncodeBitmap(bmp, q);
    }

    /// <summary>
    /// Generates an in-memory test stream frame for validating USB transport, JPEG decoding, and touch mapping
    /// without capturing the primary monitor.
    /// </summary>
    public static byte[] EncodeTestPattern(
        int width,
        int height,
        long frameSeq,
        int quality,
        double? lastTouchX,
        double? lastTouchY,
        string? lastTouchAction)
    {
        var w = Math.Clamp(width, 320, 1920);
        var h = Math.Clamp(height, 320, 1920);
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.FromArgb(14, 18, 26));

        Color[] bars =
        [
            Color.FromArgb(45, 212, 191),
            Color.FromArgb(96, 165, 250),
            Color.FromArgb(167, 139, 250),
            Color.FromArgb(245, 158, 11),
            Color.FromArgb(34, 197, 94),
            Color.FromArgb(239, 68, 68),
        ];
        var barW = Math.Max(1, w / bars.Length);
        for (var i = 0; i < bars.Length; i++)
        {
            using var b = new SolidBrush(Color.FromArgb(72, bars[i]));
            g.FillRectangle(b, i * barW, 0, i == bars.Length - 1 ? w - i * barW : barW, 24);
        }

        // Animated motion bar to verify live USB frame cadence.
        var sweepX = (int)((frameSeq * 18) % Math.Max(1, w - 96));
        using (var sweepBrush = new SolidBrush(Color.FromArgb(45, 212, 191)))
            g.FillRectangle(sweepBrush, sweepX, 36, 96, 8);

        using var borderPen = new Pen(Color.FromArgb(70, 255, 255, 255), 2);
        g.DrawRectangle(borderPen, 8, 8, w - 16, h - 16);

        using var titleFont = new Font("Segoe UI", 22, FontStyle.Bold, GraphicsUnit.Pixel);
        using var infoFont = new Font("Consolas", 16, FontStyle.Regular, GraphicsUnit.Pixel);
        using var white = new SolidBrush(Color.FromArgb(238, 242, 246));
        using var muted = new SolidBrush(Color.FromArgb(148, 163, 184));

        g.DrawString("PhoneBox 2.0 · Diagnostic Test Stream", titleFont, white, 28, 72);
        g.DrawString($"Target size: {w} × {h} px", infoFont, muted, 28, 112);
        g.DrawString($"Frame: #{frameSeq}   UTC: {DateTime.UtcNow:HH:mm:ss.fff}", infoFont, muted, 28, 138);
        g.DrawString("Waiting for virtual display driver in Windows.", infoFont, muted, 28, 164);

        if (lastTouchX is { } tx && lastTouchY is { } ty)
        {
            var px = (int)Math.Round(Math.Clamp(tx, 0.0, 1.0) * (w - 1));
            var py = (int)Math.Round(Math.Clamp(ty, 0.0, 1.0) * (h - 1));
            using var crossPen = new Pen(Color.FromArgb(245, 158, 11), 2);
            g.DrawEllipse(crossPen, px - 22, py - 22, 44, 44);
            g.DrawLine(crossPen, px - 30, py, px + 30, py);
            g.DrawLine(crossPen, px, py - 30, px, py + 30);
            g.DrawString($"Touch: {lastTouchAction ?? "move"} @ ({px}, {py})", infoFont, white, 28, 196);
        }

        return EncodeBitmap(bmp, Math.Clamp(quality, 20, 95));
    }

    private static void DrawCursor(Graphics g, int x, int y)
    {
        Point[] arrow =
        [
            new(x, y),
            new(x, y + 20),
            new(x + 5, y + 15),
            new(x + 9, y + 23),
            new(x + 12, y + 21),
            new(x + 8, y + 13),
            new(x + 15, y + 13),
        ];
        using var fill = new SolidBrush(Color.White);
        using var outline = new Pen(Color.Black, 1.8f);
        g.FillPolygon(fill, arrow);
        g.DrawPolygon(outline, arrow);
    }

    private static byte[] EncodeBitmap(Bitmap bmp, int quality)
    {
        using var ms = new MemoryStream(65_536);
        if (JpegCodec is not null)
        {
            using var ep = new EncoderParameters(1);
            ep.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
            bmp.Save(ms, JpegCodec, ep);
        }
        else
        {
            bmp.Save(ms, ImageFormat.Jpeg);
        }
        return ms.ToArray();
    }
}
#else
internal static class DisplayEncoder
{
    public static byte[] EncodeBgraToJpeg(byte[] bgra, int width, int height, int quality, int? cursorX = null, int? cursorY = null) => [];
    public static byte[] EncodeTestPattern(int width, int height, long frameSeq, int quality, double? lastTouchX, double? lastTouchY, string? lastTouchAction) => [];
}
#endif

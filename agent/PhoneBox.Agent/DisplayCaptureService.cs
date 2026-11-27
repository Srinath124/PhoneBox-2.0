using System.Drawing;
using System.Drawing.Imaging;

namespace PhoneBox.Agent;

/// <summary>
/// Prototype screen capture for the secondary-display feature.
/// NOT a real extended monitor: captures the primary screen only.
/// </summary>
public static class DisplayCaptureService
{
    public static byte[] CapturePrimaryPng()
    {
        var bounds = Screen.PrimaryScreen!.Bounds;
        using var bmp = new Bitmap(bounds.Width, bounds.Height);
        using (var g = Graphics.FromImage(bmp))
        {
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }
}

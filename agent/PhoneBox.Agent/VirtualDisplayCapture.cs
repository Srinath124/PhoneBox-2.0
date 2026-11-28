using System.Drawing;
using System.Drawing.Imaging;

namespace PhoneBox.Agent;

public static class VirtualDisplayCapture
{
    public static byte[] CaptureMonitorPng(int index)
    {
        var screens = Screen.AllScreens;
        if (index < 0 || index >= screens.Length) return Array.Empty<byte>();
        var scr = screens[index];
        var bounds = scr.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return Array.Empty<byte>();
        using var bmp = new Bitmap(bounds.Width, bounds.Height);
        using (var g = Graphics.FromImage(bmp))
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    public static int MonitorCount => Screen.AllScreens.Length;
}
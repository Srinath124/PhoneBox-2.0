using System.Drawing;
using System.Drawing.Imaging;

namespace PhoneBox.Agent;

public static class VirtualDisplayCapture
{
    public static byte[] CaptureMonitorPng(int index)
    {
        var screens = Screen.AllScreens;
        var scr = (index >= 0 && index < screens.Length) ? screens[index] : Screen.PrimaryScreen!;
        var bounds = scr.Bounds;
        using var bmp = new Bitmap(bounds.Width, bounds.Height);
        using (var g = Graphics.FromImage(bmp))
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        return ms.ToArray();
    }

    public static int MonitorCount => Screen.AllScreens.Length;
}

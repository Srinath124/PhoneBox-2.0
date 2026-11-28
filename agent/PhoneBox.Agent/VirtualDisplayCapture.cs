using System.Drawing;
using System.Drawing.Imaging;

namespace PhoneBox.Agent;

public static class VirtualDisplayCapture
{
    public static byte[] CaptureMonitorJpeg(int index, int quality = 55)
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
        var codec = ImageCodecInfo.GetImageEncoders()
            .FirstOrDefault(c => c.FormatID == ImageFormat.Jpeg.Guid);
        if (codec is null)
        {
            bmp.Save(ms, ImageFormat.Jpeg);
            return ms.ToArray();
        }

        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)quality);
        bmp.Save(ms, codec, parameters);
        return ms.ToArray();
    }

    public static int MonitorCount => Screen.AllScreens.Length;
}
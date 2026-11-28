using System.Net;
using System.Net.Sockets;

namespace PhoneBox.Agent;

/// <summary>
/// TCP streamer for Desktop Display mode. Sends JPEG frames from the selected virtual monitor.
/// This is not itself a real extended monitor; monitor registration requires an installed virtual display driver.
/// </summary>
public static class DisplayStreamServer
{
    public static void Start(int port = 9001, CancellationToken ct = default)
    {
        VirtualDisplayManager.AcquireVirtualDisplay();
        var listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync(ct);
                    _ = Task.Run(() => HandleClient(client, ct), ct);
                }
            }
            catch (OperationCanceledException) { }
            finally { listener.Stop(); }
        }, ct);
    }

    public static void Stop()
    {
        VirtualDisplayManager.ReleaseVirtualDisplay();
    }

    static async Task HandleClient(TcpClient client, CancellationToken ct)
    {
        using (client)
        using (var stream = client.GetStream())
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var idx = VirtualDisplayManager.VirtualDisplayIndex;
                    var frame = idx >= 0 ? VirtualDisplayCapture.CaptureMonitorJpeg(idx) : Array.Empty<byte>();
                    if (frame.Length == 0 || frame.Length > 10 * 1024 * 1024)
                    {
                        await Task.Delay(50, ct);
                        continue;
                    }

                    var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    var lenBytes = BitConverter.GetBytes(frame.Length);
                    var tsBytes = BitConverter.GetBytes(timestamp);
                    if (BitConverter.IsLittleEndian)
                    {
                        Array.Reverse(lenBytes);
                        Array.Reverse(tsBytes);
                    }

                    await stream.WriteAsync(lenBytes, ct);
                    await stream.WriteAsync(tsBytes, ct);
                    await stream.WriteAsync(frame, ct);
                    await Task.Delay(50, ct); // 20 FPS target
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        }
    }
}
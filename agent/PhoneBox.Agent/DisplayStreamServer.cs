using System.Net;
using System.Net.Sockets;

namespace PhoneBox.Agent;

/// <summary>
/// TCP streamer for Desktop Display mode. Sends PNG frames from the selected virtual monitor.
/// This is not itself a real extended monitor; monitor registration requires an installed virtual display driver.
/// </summary>
public static class DisplayStreamServer
{
    public static void Start(int port = 9001, CancellationToken ct = default)
    {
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
                    var frame = idx >= 0 ? VirtualDisplayCapture.CaptureMonitorPng(idx) : Array.Empty<byte>();
                    if (frame.Length == 0)
                    {
                        await Task.Delay(250, ct);
                        continue;
                    }

                    var lenBytes = BitConverter.GetBytes(frame.Length);
                    if (BitConverter.IsLittleEndian) Array.Reverse(lenBytes);
                    await stream.WriteAsync(lenBytes, ct);
                    await stream.WriteAsync(frame, ct);
                    await Task.Delay(33, ct);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
        }
    }
}
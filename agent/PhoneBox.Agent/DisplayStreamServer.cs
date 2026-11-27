using System.Net;
using System.Net.Sockets;

namespace PhoneBox.Agent;

/// <summary>
/// Prototype TCP streamer for Desktop Display mode. Sends PNG frames.
/// Not a real extended monitor.
/// </summary>
public static class DisplayStreamServer
{
    public static void Start(int port = 9001, CancellationToken ct = default)
    {
        var listener = new TcpListener(IPAddress.Any, port);
        listener.Start();
        Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(async () =>
                {
                    using var stream = client.GetStream();
                    while (!ct.IsCancellationRequested)
                    {
                        var idx = VirtualDisplayManager.IsDriverAvailable() ? VirtualDisplayManager.VirtualDisplayIndex : 0;
                        var frame = VirtualDisplayCapture.CaptureMonitorPng(idx);
                        // big-endian length prefix to match Kotlin DataInputStream.readInt
                        var lenBytes = BitConverter.GetBytes(frame.Length);
                        if (BitConverter.IsLittleEndian) Array.Reverse(lenBytes);
                        await stream.WriteAsync(lenBytes, ct);
                        await stream.WriteAsync(frame, ct);
                        await Task.Delay(100, ct);
                    }
                }, ct);
            }
        }, ct);
    }
}

using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PhoneBox.Agent;

public static class DisplayInputServer
{
    public static void Start(int port = 9002, CancellationToken ct = default)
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
                    var buf = new byte[4096];
                    while (!ct.IsCancellationRequested)
                    {
                        var n = await stream.ReadAsync(buf, ct);
                        if (n <= 0) break;
                        var json = Encoding.UTF8.GetString(buf, 0, n);
                        // Parse minimal: extract x,y as floats
                        // Real implementation should use System.Text.Json
                    }
                }, ct);
            }
        }, ct);
    }
}

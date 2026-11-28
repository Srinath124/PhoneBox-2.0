using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace PhoneBox.Agent;

public static class DisplayInputServer
{
    public static void Start(int port = 9002, CancellationToken ct = default)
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
        using (var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true))
        {
            var buffer = new StringBuilder();
            var chars = new char[4096];
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    var n = await reader.ReadAsync(chars, ct);
                    if (n <= 0) break;
                    buffer.Append(chars, 0, n);
                    ProcessBuffer(buffer);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            finally
            {
                TouchInjector.Release();
            }
        }
    }

    static void ProcessBuffer(StringBuilder buffer)
    {
        while (true)
        {
            var text = buffer.ToString();
            var idx = text.IndexOf('\n');
            if (idx < 0) return;
            var line = text.Substring(0, idx).Trim();
            buffer.Remove(0, idx + 1);
            if (string.IsNullOrEmpty(line)) continue;
            HandleMessage(line);
        }
    }

    static void HandleMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("x", out var xp) || !root.TryGetProperty("y", out var yp)) return;
            float x = xp.GetSingle();
            float y = yp.GetSingle();
            var action = root.TryGetProperty("action", out var ap) ? ap.GetString() ?? "move" : "move";
            int rotation = root.TryGetProperty("rotation", out var rp) && rp.TryGetInt32(out var r) ? r : 0;

            var idx = VirtualDisplayManager.VirtualDisplayIndex;
            if (idx < 0) idx = 0;
            var screens = Screen.AllScreens;
            if (idx >= screens.Length) return;
            var scr = screens[idx];
            var bounds = scr.Bounds;
            var (localX, localY) = TouchCoordinateMapper.Map(x, y, bounds.Width, bounds.Height, rotation);

            var virtualScreen = SystemInformation.VirtualScreen;
            var virtualX = bounds.X + localX;
            var virtualY = bounds.Y + localY;

            switch (action.ToLowerInvariant())
            {
                case "down":
                    TouchInjector.MoveAbsolute(virtualX, virtualY, virtualScreen.Width, virtualScreen.Height);
                    TouchInjector.Down();
                    break;
                case "up":
                    TouchInjector.Up();
                    break;
                case "move":
                    TouchInjector.MoveAbsolute(virtualX, virtualY, virtualScreen.Width, virtualScreen.Height);
                    break;
                case "tap":
                    TouchInjector.Tap(virtualX, virtualY, virtualScreen.Width, virtualScreen.Height);
                    break;
                case "longpress":
                    TouchInjector.LongPress(virtualX, virtualY, virtualScreen.Width, virtualScreen.Height);
                    break;
                case "scroll":
                    int delta = root.TryGetProperty("delta", out var dp) && dp.TryGetInt32(out var d) ? d : 0;
                    TouchInjector.Scroll(delta);
                    break;
            }
        }
        catch (JsonException) { }
        catch (Exception) { }
    }
}
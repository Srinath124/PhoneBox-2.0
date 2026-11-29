using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PhoneBox.Agent;

public sealed record TouchPointerItem(int Id, string? Action, double X, double Y);

public sealed record TouchInputPayload(
    string? Mode,
    string? Action,
    double X,
    double Y,
    int Id = 0,
    double? Dx = null,
    double? Dy = null,
    List<TouchPointerItem>? Pointers = null,
    string? Text = null,
    string? Key = null);

/// <summary>
/// Translates normalized phone touch and pointer coordinates on the secondary display into real Windows
/// input events via Win32 Touch Injection (<c>InjectTouchInput</c>) or multi-monitor <c>SendInput</c>.
/// </summary>
public static class DisplayInputHandler
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public static double? LastTouchX { get; private set; }
    public static double? LastTouchY { get; private set; }
    public static string? LastTouchAction { get; private set; }
    public static long TouchEventsProcessed { get; private set; }

    public static async Task HandleEndpoint(HttpContext ctx, DisplayStreamService stream, ConfigStore cfg, ILogger? log)
    {
        if (ctx.WebSockets.IsWebSocketRequest)
        {
            try
            {
                using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
                await HandleWebSocketAsync(ws, stream, cfg, log, ctx.RequestAborted);
            }
            catch (OperationCanceledException) { }
            catch (WebSocketException ex) { log?.LogDebug(ex, "Display touch WebSocket closed"); }
            finally { ReleaseAllContacts(); }
            return;
        }

        if (HttpMethods.IsPost(ctx.Request.Method))
        {
            if (ctx.Request.ContentLength is > 32_768)
            {
                ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }
            using var mem = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(mem, ctx.RequestAborted);
            if (mem.Length > 0)
            {
                ProcessPayload(mem.ToArray(), stream, cfg, log);
            }
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            return;
        }

        ctx.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
    }

    private static async Task HandleWebSocketAsync(
        WebSocket ws,
        DisplayStreamService stream,
        ConfigStore cfg,
        ILogger? log,
        CancellationToken ct)
    {
        var buffer = new byte[4096];
        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                if (ws.State == WebSocketState.CloseReceived)
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Closing", ct);
                break;
            }
            if (result.MessageType == WebSocketMessageType.Text && result.Count > 0)
            {
                ProcessPayload(buffer.AsSpan(0, result.Count), stream, cfg, log);
            }
        }
    }

    internal static void ProcessPayload(ReadOnlySpan<byte> utf8, DisplayStreamService stream, ConfigStore cfg, ILogger? log = null)
    {
        TouchInputPayload? msg;
        try
        {
            msg = JsonSerializer.Deserialize<TouchInputPayload>(utf8, JsonOpts);
        }
        catch (JsonException ex)
        {
            log?.LogDebug(ex, "Malformed display touch payload");
            return;
        }
        if (msg is null) return;

        var action = (msg.Action ?? "").Trim().ToLowerInvariant();
        if (action == "key")
        {
            TouchEventsProcessed++;
#if WINDOWS
            if (!string.IsNullOrEmpty(msg.Text)) TypeText(msg.Text!);
            else if (!string.IsNullOrEmpty(msg.Key)) SendSpecialKey(msg.Key!);
#endif
            return;
        }
        if (double.IsFinite(msg.X) && double.IsFinite(msg.Y))
        {
            LastTouchX = Math.Clamp(msg.X, 0.0, 1.0);
            LastTouchY = Math.Clamp(msg.Y, 0.0, 1.0);
            LastTouchAction = string.IsNullOrEmpty(action) ? "move" : action;
        }
        TouchEventsProcessed++;

        // Only inject Windows input when an actual secondary monitor is active; in diagnostic test mode
        // coordinates are recorded for test-card visualization without moving/clicking the primary desktop.
        var display = stream.CurrentDisplay;
        if (display is null || !cfg.Get().SecondaryDisplay.Enabled) return;

#if WINDOWS
        InjectWindowsInput(msg, display, log);
#endif
    }

    private static void ReleaseAllContacts()
    {
#if WINDOWS
        ReleaseWindowsInput();
#endif
    }

#if WINDOWS
    private static readonly Lock InputLock = new();
    private static bool _touchInitialized;
    private static bool _touchAvailable;
    private static bool _mouseDown;
    private static readonly Dictionary<int, (int X, int Y)> ActiveContacts = [];

    private static void EnsureTouchInit()
    {
        if (_touchInitialized) return;
        _touchInitialized = true;
        try
        {
            _touchAvailable = InitializeTouchInjection(10, TOUCH_FEEDBACK_DEFAULT);
        }
        catch
        {
            _touchAvailable = false;
        }
    }

    private static (int Px, int Py) MapToMonitorPixels(double normX, double normY, DisplayInfo display)
    {
        var nx = Math.Clamp(double.IsFinite(normX) ? normX : 0.0, 0.0, 1.0);
        var ny = Math.Clamp(double.IsFinite(normY) ? normY : 0.0, 0.0, 1.0);
        var px = display.Left + (int)Math.Round(nx * Math.Max(1, display.Width - 1));
        var py = display.Top + (int)Math.Round(ny * Math.Max(1, display.Height - 1));
        return (px, py);
    }

    private static void InjectWindowsInput(TouchInputPayload msg, DisplayInfo display, ILogger? log)
    {
        lock (InputLock)
        {
            var action = (msg.Action ?? "").Trim().ToLowerInvariant();
            var mode = (msg.Mode ?? "touch").Trim().ToLowerInvariant();

            if (action == "scroll")
            {
                var (px, py) = MapToMonitorPixels(msg.X, msg.Y, display);
                MoveMouseAbsolute(px, py);
                var dy = msg.Dy is { } v && double.IsFinite(v) ? (int)Math.Round(v) : 0;
                var dx = msg.Dx is { } h && double.IsFinite(h) ? (int)Math.Round(h) : 0;
                if (dy != 0) SendWheel(dy, horizontal: false);
                if (dx != 0) SendWheel(dx, horizontal: true);
                return;
            }

            if (action == "rightclick")
            {
                var (px, py) = MapToMonitorPixels(msg.X, msg.Y, display);
                SendRightClickAbsolute(px, py);
                return;
            }

            if (mode == "touch")
            {
                EnsureTouchInit();
                if (_touchAvailable && TryInjectTouchFrame(msg, display))
                    return;
            }

            // Mouse mode or fallback when Touch Injection is unavailable
            var targetX = msg.Pointers is { Count: > 0 } ? msg.Pointers[0].X : msg.X;
            var targetY = msg.Pointers is { Count: > 0 } ? msg.Pointers[0].Y : msg.Y;
            var mouseAction = msg.Pointers is { Count: > 0 }
                ? (msg.Pointers[0].Action ?? action).Trim().ToLowerInvariant()
                : action;

            var (mx, my) = MapToMonitorPixels(targetX, targetY, display);
            switch (mouseAction)
            {
                case "down":
                    MoveAndLeftDown(mx, my);
                    _mouseDown = true;
                    break;
                case "move":
                    MoveMouseAbsolute(mx, my);
                    break;
                case "up":
                case "cancel":
                    MoveAndLeftUp(mx, my);
                    _mouseDown = false;
                    break;
                case "click":
                    MoveAndLeftDown(mx, my);
                    MoveAndLeftUp(mx, my);
                    _mouseDown = false;
                    break;
            }
        }
    }

    private static bool TryInjectTouchFrame(TouchInputPayload msg, DisplayInfo display)
    {
        var items = msg.Pointers is { Count: > 0 }
            ? msg.Pointers
            : [new TouchPointerItem(msg.Id, msg.Action, msg.X, msg.Y)];

        var frameContacts = new List<POINTER_TOUCH_INFO>();
        var updates = new Dictionary<int, (int X, int Y, string Action)>();
        var toRemove = new List<int>();

        foreach (var item in items)
        {
            var act = (item.Action ?? msg.Action ?? "move").Trim().ToLowerInvariant();
            var (px, py) = MapToMonitorPixels(item.X, item.Y, display);
            updates[item.Id] = (px, py, act);
        }

        // Windows requires every currently active contact to be included alongside changing contacts.
        foreach (var existing in ActiveContacts)
        {
            if (updates.TryGetValue(existing.Key, out var u))
            {
                var flags = u.Action switch
                {
                    "up" => PointerFlags.UP | PointerFlags.INRANGE,
                    "cancel" => PointerFlags.UP | PointerFlags.CANCELED,
                    _ => PointerFlags.UPDATE | PointerFlags.INRANGE | PointerFlags.INCONTACT,
                };
                frameContacts.Add(BuildContact((uint)existing.Key, u.X, u.Y, flags));
                if (u.Action is "up" or "cancel") toRemove.Add(existing.Key);
                else ActiveContacts[existing.Key] = (u.X, u.Y);
            }
            else
            {
                frameContacts.Add(BuildContact(
                    (uint)existing.Key,
                    existing.Value.X,
                    existing.Value.Y,
                    PointerFlags.UPDATE | PointerFlags.INRANGE | PointerFlags.INCONTACT));
            }
        }

        foreach (var (id, u) in updates)
        {
            if (ActiveContacts.ContainsKey(id)) continue;
            if (u.Action == "down")
            {
                ActiveContacts[id] = (u.X, u.Y);
                frameContacts.Add(BuildContact(
                    (uint)id,
                    u.X,
                    u.Y,
                    PointerFlags.DOWN | PointerFlags.INRANGE | PointerFlags.INCONTACT));
            }
        }

        foreach (var id in toRemove) ActiveContacts.Remove(id);
        if (frameContacts.Count == 0) return true;

        var ok = InjectTouchInput((uint)frameContacts.Count, [.. frameContacts]);
        if (!ok)
        {
            ActiveContacts.Clear();
            return false;
        }
        return true;
    }

    private static void ReleaseWindowsInput()
    {
        lock (InputLock)
        {
            if (_touchAvailable && ActiveContacts.Count > 0)
            {
                var contacts = ActiveContacts
                    .Select(kv => BuildContact((uint)kv.Key, kv.Value.X, kv.Value.Y, PointerFlags.UP | PointerFlags.CANCELED))
                    .ToArray();
                try { InjectTouchInput((uint)contacts.Length, contacts); } catch { }
                ActiveContacts.Clear();
            }
            if (_mouseDown)
            {
                try
                {
                    INPUT[] up = [MouseInput(0, 0, 0, MOUSEEVENTF_LEFTUP)];
                    SendInput(1, up, Marshal.SizeOf<INPUT>());
                }
                catch { }
                _mouseDown = false;
            }
        }
    }

    private static POINTER_TOUCH_INFO BuildContact(uint id, int x, int y, PointerFlags flags) => new()
    {
        pointerInfo = new POINTER_INFO
        {
            pointerType = PointerInputType.PT_TOUCH,
            pointerId = id,
            pointerFlags = flags,
            ptPixelLocation = new POINT(x, y),
        },
        touchFlags = 0,
        touchMask = TouchMask.CONTACTAREA | TouchMask.PRESSURE,
        rcContact = new RECT(x - 4, y - 4, x + 4, y + 4),
        pressure = 512,
    };

    private static (int AbsX, int AbsY) ToVirtualDesktopAbsolute(int screenX, int screenY)
    {
        var vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        var vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        var ax = (int)Math.Round(((screenX - vx) * 65535.0) / Math.Max(1, vw - 1));
        var ay = (int)Math.Round(((screenY - vy) * 65535.0) / Math.Max(1, vh - 1));
        return (Math.Clamp(ax, 0, 65535), Math.Clamp(ay, 0, 65535));
    }

    private static void MoveMouseAbsolute(int px, int py)
    {
        var (ax, ay) = ToVirtualDesktopAbsolute(px, py);
        INPUT[] inputs = [MouseInput(ax, ay, 0, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK)];
        SendInput(1, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void MoveAndLeftDown(int px, int py)
    {
        var (ax, ay) = ToVirtualDesktopAbsolute(px, py);
        INPUT[] inputs =
        [
            MouseInput(ax, ay, 0, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK),
            MouseInput(ax, ay, 0, MOUSEEVENTF_LEFTDOWN | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK),
        ];
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void MoveAndLeftUp(int px, int py)
    {
        var (ax, ay) = ToVirtualDesktopAbsolute(px, py);
        INPUT[] inputs =
        [
            MouseInput(ax, ay, 0, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK),
            MouseInput(ax, ay, 0, MOUSEEVENTF_LEFTUP | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK),
        ];
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void SendRightClickAbsolute(int px, int py)
    {
        var (ax, ay) = ToVirtualDesktopAbsolute(px, py);
        INPUT[] inputs =
        [
            MouseInput(ax, ay, 0, MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK),
            MouseInput(ax, ay, 0, MOUSEEVENTF_RIGHTDOWN | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK),
            MouseInput(ax, ay, 0, MOUSEEVENTF_RIGHTUP | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK),
        ];
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void SendWheel(int delta, bool horizontal)
    {
        INPUT[] inputs = [MouseInput(0, 0, (uint)delta, horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL)];
        SendInput(1, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void TypeText(string text)
    {
        foreach (var ch in text)
        {
            INPUT[] inputs =
            [
                KeyboardInput(0, (ushort)ch, KEYEVENTF_UNICODE),
                KeyboardInput(0, (ushort)ch, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP),
            ];
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }
    }

    private static void SendSpecialKey(string key)
    {
        ushort vk = key.ToLowerInvariant() switch
        {
            "enter" or "return" => 0x0D,
            "backspace" or "delete" => 0x08,
            "tab" => 0x09,
            "escape" or "esc" => 0x1B,
            "space" => 0x20,
            _ => 0,
        };
        if (vk == 0) return;
        INPUT[] inputs =
        [
            KeyboardInput(vk, 0, 0),
            KeyboardInput(vk, 0, KEYEVENTF_KEYUP),
        ];
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static INPUT KeyboardInput(ushort vk, ushort scan, uint flags) => new()
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } },
    };

    private static INPUT MouseInput(int dx, int dy, uint data, uint flags) => new()
    {
        type = INPUT_MOUSE,
        u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags } },
    };

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;
    private const uint TOUCH_FEEDBACK_DEFAULT = 0x1;
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_HWHEEL = 0x01000;
    private const uint MOUSEEVENTF_VIRTUALDESK = 0x4000;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitializeTouchInjection(uint maxCount, uint dwMode);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InjectTouchInput(uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] POINTER_TOUCH_INFO[] contacts);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [Flags]
    private enum PointerFlags : uint
    {
        INRANGE = 0x00000002,
        INCONTACT = 0x00000004,
        CANCELED = 0x00008000,
        DOWN = 0x00010000,
        UPDATE = 0x00020000,
        UP = 0x00040000,
    }

    private enum PointerInputType : uint { PT_TOUCH = 0x00000002 }

    [Flags]
    private enum TouchMask : uint { CONTACTAREA = 0x00000001, PRESSURE = 0x00000004 }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT(int x, int y) { public int X = x; public int Y = y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT(int left, int top, int right, int bottom) { public int Left = left; public int Top = top; public int Right = right; public int Bottom = bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_INFO
    {
        public PointerInputType pointerType;
        public uint pointerId;
        public uint frameId;
        public PointerFlags pointerFlags;
        public IntPtr sourceDevice;
        public IntPtr hwnd;
        public POINT ptPixelLocation;
        public POINT ptHimetricLocation;
        public POINT ptPixelLocationRaw;
        public POINT ptHimetricLocationRaw;
        public uint dwTime;
        public uint historyCount;
        public int inputData;
        public uint dwKeyStates;
        public ulong performanceCount;
        public PointerFlags buttonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_TOUCH_INFO
    {
        public POINTER_INFO pointerInfo;
        public uint touchFlags;
        public TouchMask touchMask;
        public RECT rcContact;
        public RECT rcContactRaw;
        public uint orientation;
        public uint pressure;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT { public uint type; public InputUnion u; }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public nint dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public nint dwExtraInfo; }
#endif
}

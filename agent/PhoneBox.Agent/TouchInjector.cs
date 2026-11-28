using System.Runtime.InteropServices;

namespace PhoneBox.Agent;

public static class TouchInjector
{
    [DllImport("user32.dll")] static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT
    {
        public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo;
    }

    const uint INPUT_MOUSE = 0;
    const uint MOUSEEVENTF_MOVE = 0x0001;
    const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    const uint MOUSEEVENTF_LEFTUP = 0x0004;
    const uint MOUSEEVENTF_WHEEL = 0x0800;
    const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

    public static void MoveAbsolute(int x, int y, int screenW, int screenH)
    {
        var inp = new INPUT
        {
            type = INPUT_MOUSE,
            mi = new MOUSEINPUT
            {
                dx = x * 65535 / Math.Max(1, screenW - 1),
                dy = y * 65535 / Math.Max(1, screenH - 1),
                dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE
            }
        };
        SendInput(1, new[] { inp }, Marshal.SizeOf<INPUT>());
    }

    public static void Down() => SendMouse(MOUSEEVENTF_LEFTDOWN);
    public static void Up() => SendMouse(MOUSEEVENTF_LEFTUP);

    public static void Release() => SendMouse(MOUSEEVENTF_LEFTUP);

    public static void Tap(int x, int y, int w, int h)
    {
        MoveAbsolute(x, y, w, h);
        Down();
        Up();
    }

    public static void Scroll(int delta)
    {
        var inp = new INPUT
        {
            type = INPUT_MOUSE,
            mi = new MOUSEINPUT { mouseData = (uint)delta, dwFlags = MOUSEEVENTF_WHEEL }
        };
        SendInput(1, new[] { inp }, Marshal.SizeOf<INPUT>());
    }

    public static void LongPress(int x, int y, int w, int h)
    {
        MoveAbsolute(x, y, w, h);
        Down();
        _ = Task.Run(async () =>
        {
            await Task.Delay(600);
            Up();
        });
    }

    static void SendMouse(uint flags)
    {
        var inp = new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = flags } };
        SendInput(1, new[] { inp }, Marshal.SizeOf<INPUT>());
    }
}
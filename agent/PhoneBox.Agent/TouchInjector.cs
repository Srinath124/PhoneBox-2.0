using System.Runtime.InteropServices;

namespace PhoneBox.Agent;

public static class TouchInjector
{
    [DllImport("user32.dll")] static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public uint type; public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    const uint INPUT_MOUSE = 0;
    const uint MOUSEEVENTF_MOVE = 0x0001;
    const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

    public static void MoveAbsolute(int x, int y, int screenW, int screenH)
    {
        var inp = new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT {
            dx = x * 65535 / Math.Max(1, screenW - 1),
            dy = y * 65535 / Math.Max(1, screenH - 1),
            dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE } };
        SendInput(1, new[] { inp }, Marshal.SizeOf<INPUT>());
    }
}

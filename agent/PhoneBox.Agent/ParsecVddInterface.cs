using System.Runtime.InteropServices;

namespace PhoneBox.Agent;

public static class ParsecVddInterface
{
    const string DevicePath = @"\\.\ParsecVDD";
    const uint IOCTL_ADD = 0x0022E004;
    const uint IOCTL_REMOVE = 0x0022A008;
    const uint IOCTL_UPDATE = 0x0022A00C;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    static extern IntPtr CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode,
        byte[] lpInBuffer, uint nInBufferSize, byte[] lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);

    const uint GENERIC_READ = 0x80000000;
    const uint GENERIC_WRITE = 0x40000000;
    const uint OPEN_EXISTING = 3;
    static readonly IntPtr INVALID = new IntPtr(-1);

    public static IntPtr Open()
    {
        return CreateFile(DevicePath, GENERIC_READ | GENERIC_WRITE, 0, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
    }

    public static bool IsAvailable()
    {
        var h = Open();
        if (h == INVALID) return false;
        CloseHandle(h);
        return true;
    }

    public static int AddDisplay(IntPtr h)
    {
        var inBuf = new byte[32];
        var outBuf = new byte[4];
        if (!DeviceIoControl(h, IOCTL_ADD, inBuf, 32, outBuf, 4, out uint returned, IntPtr.Zero))
            return -1;
        return BitConverter.ToInt32(outBuf, 0);
    }

    public static bool RemoveDisplay(IntPtr h, int index)
    {
        var inBuf = new byte[32];
        // 16-bit big-endian index in bytes 1..2
        inBuf[1] = (byte)((index >> 8) & 0xFF);
        inBuf[2] = (byte)(index & 0xFF);
        return DeviceIoControl(h, IOCTL_REMOVE, inBuf, 32, null!, 0, out _, IntPtr.Zero);
    }

    public static void Update(IntPtr h)
    {
        var inBuf = new byte[32];
        DeviceIoControl(h, IOCTL_UPDATE, inBuf, 32, null!, 0, out _, IntPtr.Zero);
    }

    public static void Close(IntPtr h)
    {
        if (h != INVALID && h != IntPtr.Zero) CloseHandle(h);
    }
}

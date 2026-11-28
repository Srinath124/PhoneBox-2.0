using System.Runtime.InteropServices;

namespace PhoneBox.Agent;

/// <summary>
/// Parsec VDD user-mode interface. Protocol constants and IOCTL codes are taken from
/// https://github.com/nomi-san/parsec-vdd (core/parsec-vdd.h). The driver must be installed
/// separately; this code never installs it.
/// </summary>
public static class ParsecVddInterface
{
    static readonly Guid AdapterGuid = new("00b41627-04c4-429e-a26e-0265cf50c8fa");

    const uint VDD_IOCTL_ADD = 0x0022E004;
    const uint VDD_IOCTL_REMOVE = 0x0022A008;
    const uint VDD_IOCTL_UPDATE = 0x0022A00C;
    const uint VDD_IOCTL_VERSION = 0x0022E010;

    const uint GENERIC_READ = 0x80000000;
    const uint GENERIC_WRITE = 0x40000000;
    const uint FILE_SHARE_READ = 0x00000001;
    const uint FILE_SHARE_WRITE = 0x00000002;
    const uint OPEN_EXISTING = 3;
    const uint FILE_ATTRIBUTE_NORMAL = 0x00000080;
    const uint FILE_FLAG_OVERLAPPED = 0x40000000;
    static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);

    const uint DIGCF_PRESENT = 0x00000002;
    const uint DIGCF_DEVICEINTERFACE = 0x00000010;

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct OVERLAPPED
    {
        public IntPtr Internal;
        public IntPtr InternalHigh;
        public int Offset;
        public int OffsetHigh;
        public IntPtr hEvent;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    static extern IntPtr CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(IntPtr hDevice, uint dwIoControlCode,
        byte[] lpInBuffer, uint nInBufferSize, IntPtr lpOutBuffer, uint nOutBufferSize,
        out uint lpBytesReturned, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetOverlappedResult(IntPtr hFile, ref OVERLAPPED lpOverlapped,
        out uint lpNumberOfBytesTransferred, bool bWait);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateEvent(IntPtr lpEventAttributes, bool bManualReset, bool bInitialState, string? lpName);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Ansi)]
    static extern IntPtr SetupDiGetClassDevsA(ref Guid ClassGuid, string? Enumerator, IntPtr hwndParent, uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr DeviceInfoSet, IntPtr DeviceInfoData,
        ref Guid InterfaceClassGuid, uint MemberIndex, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Ansi)]
    static extern bool SetupDiGetDeviceInterfaceDetailA(IntPtr DeviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData, IntPtr DeviceInterfaceDetailData,
        uint DeviceInterfaceDetailDataSize, out uint RequiredSize, IntPtr DeviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

    public static IntPtr Open()
    {
        var devInfo = SetupDiGetClassDevsA(ref AdapterGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (devInfo == INVALID_HANDLE_VALUE) return INVALID_HANDLE_VALUE;

        var iface = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
        for (uint i = 0; ; i++)
        {
            if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref AdapterGuid, i, ref iface))
                break;

            uint required = 0;
            SetupDiGetDeviceInterfaceDetailA(devInfo, ref iface, IntPtr.Zero, 0, out required, IntPtr.Zero);
            if (required == 0) continue;

            var detail = Marshal.AllocHGlobal((int)required);
            try
            {
                // cbSize for the ANSI detail struct is 5 (DWORD + one char).
                Marshal.WriteInt32(detail, 5);
                if (SetupDiGetDeviceInterfaceDetailA(devInfo, ref iface, detail, required, out _, IntPtr.Zero))
                {
                    var path = Marshal.PtrToStringAnsi(detail + 4);
                    if (!string.IsNullOrEmpty(path))
                    {
                        var h = CreateFile(path!, GENERIC_READ | GENERIC_WRITE,
                            FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING,
                            FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OVERLAPPED, IntPtr.Zero);
                        if (h != INVALID_HANDLE_VALUE)
                        {
                            SetupDiDestroyDeviceInfoList(devInfo);
                            return h;
                        }
                    }
                }
            }
            finally { Marshal.FreeHGlobal(detail); }
        }

        SetupDiDestroyDeviceInfoList(devInfo);
        return INVALID_HANDLE_VALUE;
    }

    public static bool IsAvailable()
    {
        var h = Open();
        if (h == INVALID_HANDLE_VALUE) return false;
        var version = Version(h);
        Close(h);
        return version >= 0;
    }

    public static int Version(IntPtr h) => (int)VddIoControl(h, VDD_IOCTL_VERSION, null, 0);

    public static int AddDisplay(IntPtr h)
    {
        var idx = (int)VddIoControl(h, VDD_IOCTL_ADD, null, 0);
        Update(h);
        return idx;
    }

    public static bool RemoveDisplay(IntPtr h, int index)
    {
        // 16-bit big-endian index: low byte first in memory, as in the reference implementation.
        var data = new byte[] { (byte)(index & 0xFF), (byte)((index >> 8) & 0xFF) };
        var ok = VddIoControl(h, VDD_IOCTL_REMOVE, data, (uint)data.Length) != 0xFFFFFFFF;
        Update(h);
        return ok;
    }

    public static void Update(IntPtr h) => VddIoControl(h, VDD_IOCTL_UPDATE, null, 0);

    public static void Close(IntPtr h)
    {
        if (h != IntPtr.Zero && h != INVALID_HANDLE_VALUE) CloseHandle(h);
    }

    static uint VddIoControl(IntPtr h, uint code, byte[]? data, uint size)
    {
        if (h == IntPtr.Zero || h == INVALID_HANDLE_VALUE) return 0xFFFFFFFF;

        var inBuffer = new byte[32];
        if (data != null && size > 0)
            Buffer.BlockCopy(data, 0, inBuffer, 0, (int)Math.Min(size, inBuffer.Length));

        var outBuffer = Marshal.AllocHGlobal(4);
        Marshal.WriteInt32(outBuffer, 0);
        var overlapped = new OVERLAPPED { hEvent = CreateEvent(IntPtr.Zero, true, false, null) };
        var overlappedPtr = Marshal.AllocHGlobal(Marshal.SizeOf<OVERLAPPED>());
        Marshal.StructureToPtr(overlapped, overlappedPtr, false);

        uint bytesReturned = 0;
        bool started = DeviceIoControl(h, code, inBuffer, (uint)inBuffer.Length, outBuffer, 4, out bytesReturned, overlappedPtr);
        uint transferred = 0;
        if (!started && Marshal.GetLastWin32Error() == 997) // ERROR_IO_PENDING
        {
            if (!GetOverlappedResult(h, ref overlapped, out transferred, true))
            {
                Cleanup(overlappedPtr, overlapped.hEvent, outBuffer);
                return 0xFFFFFFFF;
            }
        }
        else if (!started)
        {
            Cleanup(overlappedPtr, overlapped.hEvent, outBuffer);
            return 0xFFFFFFFF;
        }
        else
        {
            GetOverlappedResult(h, ref overlapped, out transferred, true);
        }

        var result = (uint)Marshal.ReadInt32(outBuffer);
        Cleanup(overlappedPtr, overlapped.hEvent, outBuffer);
        return result;
    }

    static void Cleanup(IntPtr overlappedPtr, IntPtr hEvent, IntPtr outBuffer)
    {
        Marshal.FreeHGlobal(overlappedPtr);
        if (hEvent != IntPtr.Zero) CloseHandle(hEvent);
        Marshal.FreeHGlobal(outBuffer);
    }
}
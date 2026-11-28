using System.Runtime.InteropServices;

namespace PhoneBox.Agent;

/// <summary>
/// Manages an optional virtual display driver (Parsec VDD).
/// Does not install anything; only detects presence and identifies the virtual monitor.
/// </summary>
public static class VirtualDisplayManager
{
    public static bool IsDriverAvailable() => ParsecVddInterface.IsAvailable();

    public static int VirtualDisplayIndex => FindVirtualDisplayIndex();

    public static int FindVirtualDisplayIndex()
    {
        // Enumerate display devices and look for the Parsec virtual adapter.
        for (uint i = 0; ; i++)
        {
            var dd = new DISPLAY_DEVICE { cb = (uint)Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevices(null, i, ref dd, 0)) break;
            if ((dd.StateFlags & DISPLAY_DEVICE_ACTIVE) == 0) continue;
            if (!dd.DeviceString.Contains("Parsec", StringComparison.OrdinalIgnoreCase) &&
                !dd.DeviceString.Contains("VDA", StringComparison.OrdinalIgnoreCase))
                continue;

            for (int j = 0; j < Screen.AllScreens.Length; j++)
            {
                if (string.Equals(Screen.AllScreens[j].DeviceName, dd.DeviceName, StringComparison.OrdinalIgnoreCase))
                    return j;
            }
        }
        return -1;
    }

    const uint DISPLAY_DEVICE_ACTIVE = 0x00000001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    struct DISPLAY_DEVICE
    {
        public uint cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);
}
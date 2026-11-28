using System.Runtime.InteropServices;
using System.Threading;

namespace PhoneBox.Agent;

/// <summary>
/// Manages an optional virtual display driver (Parsec VDD).
/// Does not install anything; only detects, creates, identifies, and cleans up the virtual monitor.
/// </summary>
public static class VirtualDisplayManager
{
    private static readonly object Sync = new();
    private static IntPtr _handle = new(-1);
    private static int _driverDisplayIndex = -1;
    private static int _monitorIndex = -1;
    private static CancellationTokenSource? _keepAliveCts;
    private static Task? _keepAliveTask;

    public static bool IsDriverAvailable() => ParsecVddInterface.IsAvailable();

    public static int VirtualDisplayIndex
    {
        get
        {
            lock (Sync)
            {
                if (_monitorIndex >= 0) return _monitorIndex;
            }
            return FindVirtualDisplayIndex();
        }
    }

    public static int AcquireVirtualDisplay()
    {
        lock (Sync)
        {
            if (_monitorIndex >= 0) return _monitorIndex;
            if (!IsDriverAvailable()) return -1;

            var handle = ParsecVddInterface.Open();
            if (handle == IntPtr.Zero || handle == new IntPtr(-1)) return -1;

            var driverIndex = ParsecVddInterface.AddDisplay(handle);
            if (driverIndex < 0)
            {
                ParsecVddInterface.Close(handle);
                return -1;
            }

            _handle = handle;
            _driverDisplayIndex = driverIndex;
            _keepAliveCts = new CancellationTokenSource();
            var token = _keepAliveCts.Token;
            var capturedHandle = handle;
            _keepAliveTask = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    try { ParsecVddInterface.Update(capturedHandle); } catch { }
                    try { await Task.Delay(50, token); } catch (OperationCanceledException) { break; }
                }
            }, token);
        }

        for (int i = 0; i < 50; i++)
        {
            var found = FindVirtualDisplayIndex();
            if (found >= 0)
            {
                lock (Sync) _monitorIndex = found;
                return found;
            }
            Thread.Sleep(100);
        }

        ReleaseVirtualDisplay();
        return -1;
    }

    public static void ReleaseVirtualDisplay()
    {
        lock (Sync)
        {
            _keepAliveCts?.Cancel();
            try { _keepAliveTask?.Wait(1000); } catch { }
            _keepAliveCts?.Dispose();
            _keepAliveCts = null;
            _keepAliveTask = null;

            if (_handle != IntPtr.Zero && _handle != new IntPtr(-1))
            {
                if (_driverDisplayIndex >= 0)
                    ParsecVddInterface.RemoveDisplay(_handle, _driverDisplayIndex);
                ParsecVddInterface.Close(_handle);
            }

            _handle = new IntPtr(-1);
            _driverDisplayIndex = -1;
            _monitorIndex = -1;
        }
    }

    public static int FindVirtualDisplayIndex()
    {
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
using System.Runtime.InteropServices;
#if WINDOWS
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
#endif

namespace PhoneBox.Agent;

public sealed record DisplayInfo(
    int Width,
    int Height,
    int Left,
    int Top,
    string DeviceName,
    string AdapterName,
    bool IsVirtual);

public sealed record MonitorEntry(
    string DeviceName,
    string AdapterName,
    int Width,
    int Height,
    int Left,
    int Top,
    bool IsPrimary,
    bool IsVirtual);

#if WINDOWS

/// <summary>
/// Enumerates real Windows extended monitors and captures frames exclusively from a secondary
/// (non-primary) monitor using DXGI Desktop Duplication. Never falls back to capturing the primary screen.
/// </summary>
public sealed class DisplayCapture : IDisposable
{
    private static readonly FeatureLevel[] FeatureLevels =
    [
        FeatureLevel.Level_11_1,
        FeatureLevel.Level_11_0,
        FeatureLevel.Level_10_1,
        FeatureLevel.Level_10_0,
    ];

    private static readonly string[] VirtualKeywords =
    [
        "virtual", "idd", "vdd", "indirect", "mttvdd", "parsec", "display driver", "phonebox"
    ];

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _stagingTexture;
    private byte[] _desktopBgra = [];
    private byte[] _rowScratch = [];
    private bool _hasDesktopFrame;
    private int _pointerX;
    private int _pointerY;
    private bool _pointerVisible;

    public DisplayInfo? CurrentDisplay { get; private set; }
    public bool NeedsReinit { get; private set; }

    /// <summary>Enumerates attached desktop monitors via DXGI paired with Win32 primary-monitor info.</summary>
    public static IReadOnlyList<MonitorEntry> ListMonitors()
    {
        var win32Primary = QueryPrimaryDeviceMap();
        var list = new List<MonitorEntry>();
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint a = 0; factory.EnumAdapters1((int)a, out var adapter).Success; a++)
            {
                using (adapter)
                {
                    var adapterName = adapter.Description1.Description?.TrimEnd('\0') ?? "";
                    for (uint o = 0; adapter.EnumOutputs((int)o, out var output).Success; o++)
                    {
                        using (output)
                        {
                            var desc = output.Description;
                            if (!desc.AttachedToDesktop) continue;
                            var dev = (desc.DeviceName ?? "").TrimEnd('\0');
                            var coords = desc.DesktopCoordinates;
                            var w = coords.Right - coords.Left;
                            var h = coords.Bottom - coords.Top;
                            if (w <= 0 || h <= 0) continue;

                            var isPrimary = win32Primary.TryGetValue(dev, out var p)
                                ? p
                                : (coords.Left == 0 && coords.Top == 0);
                            var isVirtual = IsVirtualMonitor(dev, adapterName);
                            list.Add(new MonitorEntry(dev, adapterName, w, h, coords.Left, coords.Top, isPrimary, isVirtual));
                        }
                    }
                }
            }
        }
        catch
        {
            // Return whatever was collected if DXGI enumeration fails (e.g. session 0 / RDP transition).
        }
        return list;
    }

    public bool Initialize(string? deviceNameHint, out string statusReason)
    {
        DisposeResources();
        NeedsReinit = false;
        _hasDesktopFrame = false;
        _pointerVisible = false;

        var win32Primary = QueryPrimaryDeviceMap();
        try
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            IDXGIAdapter1? chosenAdapter = null;
            IDXGIOutput? chosenOutput = null;
            MonitorEntry? chosenEntry = null;
            var bestScore = int.MinValue;

            for (uint a = 0; factory.EnumAdapters1((int)a, out var adapter).Success; a++)
            {
                var adapterName = adapter.Description1.Description?.TrimEnd('\0') ?? "";
                var keepAdapter = false;
                for (uint o = 0; adapter.EnumOutputs((int)o, out var output).Success; o++)
                {
                    var desc = output.Description;
                    var dev = (desc.DeviceName ?? "").TrimEnd('\0');
                    var coords = desc.DesktopCoordinates;
                    var w = coords.Right - coords.Left;
                    var h = coords.Bottom - coords.Top;
                    var isPrimary = win32Primary.TryGetValue(dev, out var p)
                        ? p
                        : (coords.Left == 0 && coords.Top == 0);

                    if (!desc.AttachedToDesktop || w <= 0 || h <= 0 || isPrimary)
                    {
                        output.Dispose();
                        continue;
                    }

                    var isVirtual = IsVirtualMonitor(dev, adapterName);
                    int score;
                    if (!string.IsNullOrWhiteSpace(deviceNameHint))
                    {
                        if (!string.Equals(dev, deviceNameHint.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            output.Dispose();
                            continue;
                        }
                        score = 1000;
                    }
                    else
                    {
                        score = (isVirtual ? 100 : 10) + (int)o;
                    }

                    if (score > bestScore)
                    {
                        bestScore = score;
                        chosenOutput?.Dispose();
                        if (chosenAdapter is not null && !ReferenceEquals(chosenAdapter, adapter))
                        {
                            chosenAdapter.Dispose();
                        }
                        chosenAdapter = adapter;
                        chosenOutput = output;
                        chosenEntry = new MonitorEntry(dev, adapterName, w, h, coords.Left, coords.Top, false, isVirtual);
                        keepAdapter = true;
                    }
                    else
                    {
                        output.Dispose();
                    }
                }
                if (!keepAdapter) adapter.Dispose();
            }

            if (chosenAdapter is null || chosenOutput is null || chosenEntry is null)
            {
                statusReason = string.IsNullOrWhiteSpace(deviceNameHint)
                    ? "no_display"
                    : "no_display";
                return false;
            }

            using (chosenAdapter)
            using (chosenOutput)
            {
                var createResult = D3D11.D3D11CreateDevice(
                    chosenAdapter,
                    DriverType.Unknown,
                    DeviceCreationFlags.BgraSupport,
                    FeatureLevels,
                    out var device,
                    out _,
                    out var context);

                if (createResult.Failure || device is null || context is null)
                {
                    device?.Dispose();
                    context?.Dispose();
                    statusReason = $"d3d11_failed ({createResult.Code})";
                    return false;
                }

                _device = device;
                _context = context;

                using var output1 = chosenOutput.QueryInterface<IDXGIOutput1>();
                _duplication = output1.DuplicateOutput(device);

                var texDesc = new Texture2DDescription
                {
                    Width = chosenEntry.Width,
                    Height = chosenEntry.Height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Staging,
                    BindFlags = BindFlags.None,
                    CPUAccessFlags = CpuAccessFlags.Read,
                    MiscFlags = ResourceOptionFlags.None,
                };
                _stagingTexture = device.CreateTexture2D(texDesc);
                var byteLen = checked(chosenEntry.Width * chosenEntry.Height * 4);
                _desktopBgra = new byte[byteLen];
                _rowScratch = new byte[chosenEntry.Width * 4];

                CurrentDisplay = new DisplayInfo(
                    chosenEntry.Width,
                    chosenEntry.Height,
                    chosenEntry.Left,
                    chosenEntry.Top,
                    chosenEntry.DeviceName,
                    chosenEntry.AdapterName,
                    chosenEntry.IsVirtual);

                statusReason = "ready";
                return true;
            }
        }
        catch (Exception ex)
        {
            DisposeResources();
            statusReason = ex.Message;
            return false;
        }
    }

    public enum AcquireStatus { Updated, Unchanged, AccessLost, Failed }

    /// <summary>
    /// Attempts to acquire the next desktop or cursor frame from the virtual display and encode it as JPEG.
    /// </summary>
    public AcquireStatus TryAcquireJpeg(int qualityPercent, int timeoutMs, out byte[]? jpegBytes)
    {
        jpegBytes = null;
        if (_duplication is null || _context is null || _stagingTexture is null || CurrentDisplay is not { } disp)
        {
            NeedsReinit = true;
            return AcquireStatus.Failed;
        }

        IDXGIResource? desktopResource = null;
        var frameHeld = false;
        try
        {
            var res = _duplication.AcquireNextFrame(timeoutMs, out var frameInfo, out desktopResource);
            if (res == Vortice.DXGI.ResultCode.WaitTimeout)
            {
                return AcquireStatus.Unchanged;
            }
            if (res == Vortice.DXGI.ResultCode.AccessLost)
            {
                NeedsReinit = true;
                return AcquireStatus.AccessLost;
            }
            if (res.Failure)
            {
                NeedsReinit = true;
                return AcquireStatus.Failed;
            }

            frameHeld = true;

            var pointerUpdated = false;
            if (frameInfo.LastMouseUpdateTime > 0)
            {
                _pointerVisible = frameInfo.PointerPosition.Visible;
                _pointerX = frameInfo.PointerPosition.Position.X;
                _pointerY = frameInfo.PointerPosition.Position.Y;
                pointerUpdated = true;
            }

            var imageUpdated = frameInfo.AccumulatedFrames > 0 || !_hasDesktopFrame;
            if (imageUpdated && desktopResource is not null)
            {
                using var tex = desktopResource.QueryInterface<ID3D11Texture2D>();
                _context.CopyResource(_stagingTexture, tex);
                _duplication.ReleaseFrame();
                frameHeld = false;

                var mapped = _context.Map(_stagingTexture, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try
                {
                    var rowBytes = disp.Width * 4;
                    var srcPitch = mapped.RowPitch;
                    for (var y = 0; y < disp.Height; y++)
                    {
                        var srcRow = mapped.DataPointer + y * srcPitch;
                        Marshal.Copy(srcRow, _rowScratch, 0, rowBytes);
                        Buffer.BlockCopy(_rowScratch, 0, _desktopBgra, y * rowBytes, rowBytes);
                    }
                    _hasDesktopFrame = true;
                }
                finally
                {
                    _context.Unmap(_stagingTexture, 0);
                }
            }
            else
            {
                _duplication.ReleaseFrame();
                frameHeld = false;
            }

            if (!_hasDesktopFrame || (!imageUpdated && !pointerUpdated))
            {
                return AcquireStatus.Unchanged;
            }

            jpegBytes = DisplayEncoder.EncodeBgraToJpeg(
                _desktopBgra,
                disp.Width,
                disp.Height,
                qualityPercent,
                _pointerVisible ? _pointerX : null,
                _pointerVisible ? _pointerY : null);
            return AcquireStatus.Updated;
        }
        catch
        {
            NeedsReinit = true;
            return AcquireStatus.Failed;
        }
        finally
        {
            desktopResource?.Dispose();
            if (frameHeld)
            {
                try { _duplication?.ReleaseFrame(); } catch { }
            }
        }
    }

    private static bool IsVirtualMonitor(string deviceName, string adapterName)
    {
        var combined = $"{deviceName} {adapterName}".ToLowerInvariant();
        foreach (var kw in VirtualKeywords)
        {
            if (combined.Contains(kw, StringComparison.Ordinal)) return true;
        }
        var monitorDesc = QueryMonitorDeviceString(deviceName);
        if (!string.IsNullOrEmpty(monitorDesc))
        {
            var low = monitorDesc.ToLowerInvariant();
            foreach (var kw in VirtualKeywords)
            {
                if (low.Contains(kw, StringComparison.Ordinal)) return true;
            }
        }
        return false;
    }

    private static Dictionary<string, bool> QueryPrimaryDeviceMap()
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfoW(hMon, ref mi) && !string.IsNullOrEmpty(mi.szDevice))
            {
                map[mi.szDevice] = (mi.dwFlags & MONITORINFOF_PRIMARY) != 0;
            }
            return true;
        }, IntPtr.Zero);
        return map;
    }

    private static string? QueryMonitorDeviceString(string displayDevice)
    {
        var dd = new DISPLAY_DEVICEW { cb = Marshal.SizeOf<DISPLAY_DEVICEW>() };
        if (EnumDisplayDevicesW(displayDevice, 0, ref dd, 0))
            return dd.DeviceString;
        return null;
    }

    private void DisposeResources()
    {
        try { _duplication?.Dispose(); } catch { }
        try { _stagingTexture?.Dispose(); } catch { }
        try { _context?.Dispose(); } catch { }
        try { _device?.Dispose(); } catch { }
        _duplication = null;
        _stagingTexture = null;
        _context = null;
        _device = null;
        CurrentDisplay = null;
    }

    public void Dispose() => DisposeResources();

    private const uint MONITORINFOF_PRIMARY = 1;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICEW lpDisplayDevice, uint dwFlags);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICEW
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public uint StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }
}
#else
public sealed class DisplayCapture : IDisposable
{
    public DisplayInfo? CurrentDisplay => null;
    public bool NeedsReinit => false;
    public enum AcquireStatus { Updated, Unchanged, AccessLost, Failed }
    public static IReadOnlyList<MonitorEntry> ListMonitors() => [];
    public bool Initialize(string? deviceNameHint, out string statusReason) { statusReason = "windows_required"; return false; }
    public AcquireStatus TryAcquireJpeg(int qualityPercent, int timeoutMs, out byte[]? jpegBytes) { jpegBytes = null; return AcquireStatus.Failed; }
    public void Dispose() { }
}
#endif


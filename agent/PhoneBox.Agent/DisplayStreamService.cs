using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Channels;

namespace PhoneBox.Agent;

public sealed record DisplayFrame(byte[] JpegBytes, int Width, int Height, long Sequence, long TimestampMs);

/// <summary>
/// Captures frames from an extended Windows monitor (never the primary monitor) and streams them as MJPEG
/// over the PhoneBox USB/local channels. Also supports an explicit diagnostic test pattern stream when
/// requested so USB transport and touch mapping can be tested prior to installing a virtual display driver.
/// </summary>
public sealed class DisplayStreamService(ConfigStore cfg, ILogger<DisplayStreamService> log) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, Subscriber> _subscribers = new();
    private DisplayFrame? _lastRealFrame;
    private long _lastRealPublishMs;
    private long _sequence;
    private long _framesInWindow;
    private long _bytesInWindow;
    private long _windowStartMs = Environment.TickCount64;
    private double _fps;
    private long _bytesPerSecond;
    private int _lastLatencyMs;

    private sealed record Subscriber(bool TestMode, Channel<DisplayFrame> Channel);

    public bool Enabled => cfg.Get().SecondaryDisplay.Enabled;
    public string Status { get; private set; } = "disabled";
    public string? LastError { get; private set; }
    public DisplayInfo? CurrentDisplay { get; private set; }
    public double FramesPerSecond => Math.Round(_fps, 1);
    public long BytesPerSecond => _bytesPerSecond;
    public int LastFrameLatencyMs => _lastLatencyMs;
    public long FrameCount => Volatile.Read(ref _sequence);
    public int SubscriberCount => _subscribers.Count;
    public IReadOnlyList<MonitorEntry> Monitors => DisplayCapture.ListMonitors();

    public object Snapshot()
    {
        var disp = CurrentDisplay;
        var s = cfg.Get().SecondaryDisplay;
        return new
        {
            enabled = s.Enabled,
            status = Status,
            error = LastError,
            targetFps = s.TargetFps,
            jpegQuality = s.JpegQuality,
            monitorDeviceName = s.MonitorDeviceName,
            width = disp?.Width ?? (Status == "test" ? s.TestWidth : 0),
            height = disp?.Height ?? (Status == "test" ? s.TestHeight : 0),
            left = disp?.Left ?? 0,
            top = disp?.Top ?? 0,
            deviceName = disp?.DeviceName,
            adapterName = disp?.AdapterName,
            isVirtual = disp?.IsVirtual ?? false,
            fps = FramesPerSecond,
            latencyMs = LastFrameLatencyMs,
            bytesPerSecond = BytesPerSecond,
            frameCount = FrameCount,
            subscribers = SubscriberCount,
            monitors = Monitors,
            driverInstalled = Monitors.Any(m => !m.IsPrimary && m.IsVirtual),
            lastTouch = DisplayInputHandler.LastTouchX is { } tx && DisplayInputHandler.LastTouchY is { } ty
                ? new { x = tx, y = ty, action = DisplayInputHandler.LastTouchAction, count = DisplayInputHandler.TouchEventsProcessed }
                : null,
        };
    }

    public async Task StreamHttpAsync(HttpContext ctx, bool testMode, CancellationToken ct)
    {
        ctx.Response.StatusCode = StatusCodes.Status200OK;
        ctx.Response.ContentType = "multipart/x-mixed-replace; boundary=frame";
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["X-Accel-Buffering"] = "no";

        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<DisplayFrame>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true,
        });

        _subscribers[id] = new Subscriber(testMode, channel);
        log.LogInformation("Secondary display stream opened (subscribers: {Count}, testMode: {Test})", _subscribers.Count, testMode);

        try
        {
            if (!testMode && _lastRealFrame is { } cached)
            {
                await WriteFrameAsync(ctx.Response, cached, ct);
            }

            await foreach (var frame in channel.Reader.ReadAllAsync(ct))
            {
                await WriteFrameAsync(ctx.Response, frame, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        finally
        {
            _subscribers.TryRemove(id, out _);
            channel.Writer.TryComplete();
            log.LogInformation("Secondary display stream closed (subscribers: {Count})", _subscribers.Count);
        }
    }

    private static async Task WriteFrameAsync(HttpResponse response, DisplayFrame frame, CancellationToken ct)
    {
        var header = string.Create(CultureInfo.InvariantCulture,
            $"--frame\r\nContent-Type: image/jpeg\r\nContent-Length: {frame.JpegBytes.Length}\r\nX-Frame-Width: {frame.Width}\r\nX-Frame-Height: {frame.Height}\r\nX-Frame-Seq: {frame.Sequence}\r\nX-Capture-Ts: {frame.TimestampMs}\r\n\r\n");
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await response.Body.WriteAsync(headerBytes, ct);
        await response.Body.WriteAsync(frame.JpegBytes, ct);
        await response.Body.WriteAsync("\r\n"u8.ToArray(), ct);
        await response.Body.FlushAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var capture = new DisplayCapture();
        var lastHint = "";

        while (!ct.IsCancellationRequested)
        {
            var settings = cfg.Get().SecondaryDisplay;
            var hasTestSubscriber = _subscribers.Values.Any(s => s.TestMode);
            var hasRealSubscriber = _subscribers.Values.Any(s => !s.TestMode);

            if (!settings.Enabled && !hasTestSubscriber)
            {
                if (capture.CurrentDisplay is not null) capture.Dispose();
                CurrentDisplay = null;
                _lastRealFrame = null;
                Status = "disabled";
                LastError = null;
                ResetRateMetrics();
                await Task.Delay(250, ct);
                continue;
            }

            // Diagnostic test pattern mode (when explicitly requested via ?test=1 and real capture isn't active)
            if (hasTestSubscriber && (!settings.Enabled || capture.CurrentDisplay is null))
            {
                var sw = Stopwatch.StartNew();
                var seq = Interlocked.Increment(ref _sequence);
                var jpeg = DisplayEncoder.EncodeTestPattern(
                    settings.TestWidth,
                    settings.TestHeight,
                    seq,
                    settings.JpegQuality,
                    DisplayInputHandler.LastTouchX,
                    DisplayInputHandler.LastTouchY,
                    DisplayInputHandler.LastTouchAction);

                sw.Stop();
                var frame = new DisplayFrame(jpeg, settings.TestWidth, settings.TestHeight, seq, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                PublishToSubscribers(frame, testOnly: true);
                RecordFrameMetrics((int)sw.ElapsedMilliseconds, jpeg.Length);
                if (!settings.Enabled) Status = "test";
            }

            if (!settings.Enabled)
            {
                var waitMs = Math.Max(15, (1000 / Math.Clamp(settings.TargetFps, 1, 60)));
                await Task.Delay(waitMs, ct);
                continue;
            }

            if (!OperatingSystem.IsWindows())
            {
                Status = "unsupported_os";
                LastError = "Virtual extended display capture requires Windows.";
                await Task.Delay(1000, ct);
                continue;
            }

            if (!string.Equals(lastHint, settings.MonitorDeviceName ?? "", StringComparison.OrdinalIgnoreCase) && capture.CurrentDisplay is not null)
            {
                capture.Dispose();
                CurrentDisplay = null;
            }
            lastHint = settings.MonitorDeviceName ?? "";

            if (capture.CurrentDisplay is null || capture.NeedsReinit)
            {
                if (!capture.Initialize(settings.MonitorDeviceName, out var reason))
                {
                    CurrentDisplay = null;
                    _lastRealFrame = null;
                    Status = hasTestSubscriber ? "test" : "no_display";
                    LastError = reason == "no_display"
                        ? "No secondary/virtual display detected in Windows. Install Virtual Display Driver and extend desktop."
                        : reason;
                    if (!hasTestSubscriber) ResetRateMetrics();
                    await Task.Delay(hasTestSubscriber ? 100 : 1500, ct);
                    continue;
                }

                CurrentDisplay = capture.CurrentDisplay;
                LastError = null;
                log.LogInformation("Secondary display bound to {Device} ({Adapter}) {W}x{H} at ({X},{Y})",
                    CurrentDisplay!.DeviceName, CurrentDisplay.AdapterName, CurrentDisplay.Width, CurrentDisplay.Height,
                    CurrentDisplay.Left, CurrentDisplay.Top);
            }

            // Do not spin GPU/CPU encoding if no phone is streaming yet, keep binding verified.
            if (!hasRealSubscriber && !hasTestSubscriber)
            {
                Status = "ready";
                ResetRateMetrics();
                await Task.Delay(250, ct);
                continue;
            }

            var frameIntervalMs = 1000 / Math.Clamp(settings.TargetFps, 1, 60);
            var loopSw = Stopwatch.StartNew();

            var acquire = capture.TryAcquireJpeg(settings.JpegQuality, Math.Min(frameIntervalMs, 50), out var jpegBytes);
            switch (acquire)
            {
                case DisplayCapture.AcquireStatus.Updated when jpegBytes is not null && capture.CurrentDisplay is { } disp:
                {
                    Status = "streaming";
                    LastError = null;
                    var seq = Interlocked.Increment(ref _sequence);
                    var frame = new DisplayFrame(jpegBytes, disp.Width, disp.Height, seq, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    _lastRealFrame = frame;
                    _lastRealPublishMs = Environment.TickCount64;
                    PublishToSubscribers(frame, testOnly: false);
                    RecordFrameMetrics((int)loopSw.ElapsedMilliseconds, jpegBytes.Length);
                    break;
                }
                case DisplayCapture.AcquireStatus.Unchanged:
                    Status = _lastRealFrame is not null ? "streaming" : "paused";
                    if (_lastRealFrame is { } keepAlive && Environment.TickCount64 - _lastRealPublishMs >= 2000)
                    {
                        _lastRealPublishMs = Environment.TickCount64;
                        PublishToSubscribers(keepAlive, testOnly: false);
                    }
                    break;
                case DisplayCapture.AcquireStatus.AccessLost:
                    Status = "paused";
                    LastError = "Display session temporarily unavailable (lock screen or mode switch).";
                    capture.Dispose();
                    CurrentDisplay = null;
                    await Task.Delay(500, ct);
                    continue;
                default:
                    Status = "paused";
                    LastError = "Frame capture interrupted; retrying.";
                    capture.Dispose();
                    CurrentDisplay = null;
                    await Task.Delay(500, ct);
                    continue;
            }

            var elapsed = (int)loopSw.ElapsedMilliseconds;
            var remaining = frameIntervalMs - elapsed;
            if (remaining > 1) await Task.Delay(remaining, ct);
        }
    }

    private void PublishToSubscribers(DisplayFrame frame, bool testOnly)
    {
        foreach (var kv in _subscribers)
        {
            if (testOnly && !kv.Value.TestMode) continue;
            if (!testOnly && kv.Value.TestMode && CurrentDisplay is not null)
            {
                // Even a test subscriber sees real frames once a real display comes online.
                kv.Value.Channel.Writer.TryWrite(frame);
                continue;
            }
            if (kv.Value.TestMode == testOnly)
            {
                kv.Value.Channel.Writer.TryWrite(frame);
            }
        }
    }

    private void RecordFrameMetrics(int latencyMs, int byteCount)
    {
        _lastLatencyMs = latencyMs;
        _framesInWindow++;
        _bytesInWindow += byteCount;
        var now = Environment.TickCount64;
        var deltaMs = now - _windowStartMs;
        if (deltaMs >= 1000)
        {
            _fps = (_framesInWindow * 1000.0) / deltaMs;
            _bytesPerSecond = (_bytesInWindow * 1000L) / deltaMs;
            _framesInWindow = 0;
            _bytesInWindow = 0;
            _windowStartMs = now;
        }
    }

    private void ResetRateMetrics()
    {
        _fps = 0;
        _bytesPerSecond = 0;
        _lastLatencyMs = 0;
        _framesInWindow = 0;
        _bytesInWindow = 0;
        _windowStartMs = Environment.TickCount64;
    }
}

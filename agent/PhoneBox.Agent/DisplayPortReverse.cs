using Microsoft.Extensions.Hosting;
using System.Diagnostics;

namespace PhoneBox.Agent;

public sealed class DisplayPortReverse(AdbReverse adb, ILogger<DisplayPortReverse> log) : BackgroundService
{
    static readonly int[] Ports = [9001, 9002];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        adb.StateChanged += () => _ = ConfigureAsync(adb.DeviceList, stoppingToken);
        await ConfigureAsync(adb.DeviceList, stoppingToken);
        try { await Task.Delay(Timeout.Infinite, stoppingToken); }
        catch (OperationCanceledException) { }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await RemoveAsync(adb.DeviceList, cancellationToken);
        await base.StopAsync(cancellationToken);
    }

    async Task ConfigureAsync(string[] devices, CancellationToken ct)
    {
        var adbPath = AdbReverse.FindAdb(null);
        if (string.IsNullOrWhiteSpace(adbPath)) return;
        foreach (var device in devices)
        {
            foreach (var port in Ports)
            {
                try
                {
                    await RunAdbAsync(adbPath, ["-s", device, "reverse", $"tcp:{port}", $"tcp:{port}"], ct);
                }
                catch (Exception ex)
                {
                    log.LogWarning("Could not set adb reverse for {Device} port {Port}: {Message}", device, port, ex.Message);
                }
            }
        }
    }

    async Task RemoveAsync(string[] devices, CancellationToken ct)
    {
        var adbPath = AdbReverse.FindAdb(null);
        if (string.IsNullOrWhiteSpace(adbPath)) return;
        foreach (var device in devices)
        {
            foreach (var port in Ports)
            {
                try
                {
                    await RunAdbAsync(adbPath, ["-s", device, "reverse", "--remove", $"tcp:{port}"], ct);
                }
                catch { }
            }
        }
    }

    static Task RunAdbAsync(string adbPath, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(adbPath);
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        return Task.Run(async () =>
        {
            using var p = Process.Start(psi)!;
            await p.WaitForExitAsync(ct);
        }, ct);
    }
}
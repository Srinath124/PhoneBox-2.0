using Microsoft.Extensions.Hosting;

namespace PhoneBox.Agent;

public sealed class DisplayServersHostedService(ILogger<DisplayServersHostedService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            DisplayStreamServer.Start(9001, stoppingToken);
            DisplayInputServer.Start(9002, stoppingToken);
            VirtualDisplayManager.AcquireVirtualDisplay();
            log.LogInformation("Desktop display TCP servers started on ports 9001 and 9002");
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) { }
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        DisplayStreamServer.Stop();
        return base.StopAsync(cancellationToken);
    }
}
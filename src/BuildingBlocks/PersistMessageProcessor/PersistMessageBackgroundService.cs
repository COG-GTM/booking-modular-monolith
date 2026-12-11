using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.PersistMessageProcessor;

public interface IPersistMessageBackgroundService : IHostedService { }

public class PersistMessageBackgroundService(
    ILogger<PersistMessageBackgroundService> logger,
    IServiceProvider serviceProvider,
    IOptions<PersistMessageOptions> options,
    IHostApplicationLifetime lifetime
) : BackgroundService, IPersistMessageBackgroundService
{
    private PersistMessageOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("PersistMessage Background Service Start");

        // Wait until every hosted service (including the message bus) has started before publishing.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
        {
            await started.Task.WaitAsync(stoppingToken);
        }

        await ProcessAsync(stoppingToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("PersistMessage Background Service Stop");

        return base.StopAsync(cancellationToken);
    }

    private async Task ProcessAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await using (var scope = serviceProvider.CreateAsyncScope())
            {
                var service = scope.ServiceProvider.GetRequiredService<IPersistMessageProcessor>();
                await service.ProcessAllAsync(stoppingToken);
            }

            var delay = _options.Interval is { }
                ? TimeSpan.FromSeconds((int)_options.Interval)
                : TimeSpan.FromSeconds(30);

            await Task.Delay(delay, stoppingToken);
        }
    }
}

public class PersistMessageBackgroundService<TModule>(
    ILogger<PersistMessageBackgroundService<TModule>> logger,
    IServiceProvider serviceProvider,
    IOptions<PersistMessageOptions> options,
    IConfiguration configuration,
    PersistMessageModuleOptions<TModule> moduleOptions,
    IHostApplicationLifetime lifetime
) : BackgroundService, IPersistMessageBackgroundService
{
    private readonly PersistMessageOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var moduleEnabled =
            configuration.GetValue<bool?>($"Modules:{moduleOptions.ModuleName}:BackgroundProcessingEnabled") ?? true;

        if (!_options.Enabled || !moduleEnabled)
        {
            logger.LogInformation(
                "PersistMessage Background Service for {Module} is disabled (Enabled={Enabled}, ModuleBackgroundProcessingEnabled={ModuleEnabled}).",
                moduleOptions.ModuleName,
                _options.Enabled,
                moduleEnabled
            );
            return;
        }

        logger.LogInformation("PersistMessage Background Service Start for {Module}", moduleOptions.ModuleName);

        // Wait until every hosted service (including the message bus) has started before publishing.
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
        {
            await started.Task.WaitAsync(stoppingToken);
        }

        await ProcessAsync(stoppingToken);
    }

    public override Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("PersistMessage Background Service Stop for {Module}", moduleOptions.ModuleName);

        return base.StopAsync(cancellationToken);
    }

    private async Task ProcessAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = serviceProvider.CreateAsyncScope();
                var service = scope.ServiceProvider.GetRequiredService<IPersistMessageProcessor<TModule>>();
                await service.ProcessAllAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (System.Exception ex)
            {
                logger.LogError(ex, "Error while processing persisted messages for {Module}", moduleOptions.ModuleName);
            }

            var delay = _options.Interval is { }
                ? TimeSpan.FromSeconds((int)_options.Interval)
                : TimeSpan.FromSeconds(30);

            await Task.Delay(delay, stoppingToken);
        }
    }
}

using BuildingBlocks.PersistMessageProcessor;
using Flight;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Unit.Test.Messaging;

public class ModuleOutboxShutdownTests
{
    [Fact]
    public async Task should_stop_without_polling_when_shutdown_precedes_application_startup()
    {
        using var applicationStarted = new CancellationTokenSource();
        var lifetimeRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStarted.Returns(_ =>
        {
            lifetimeRead.TrySetResult();
            return applicationStarted.Token;
        });
        var processor = Substitute.For<IPersistMessageProcessor<FlightRoot>>();
        await using var provider = new ServiceCollection()
            .AddScoped<IPersistMessageProcessor<FlightRoot>>(_ => processor)
            .BuildServiceProvider();
        using var worker = new PersistMessageBackgroundService<FlightRoot>(
            NullLogger<PersistMessageBackgroundService<FlightRoot>>.Instance,
            provider,
            Options.Create(new PersistMessageOptions()),
            new ConfigurationBuilder().Build(),
            new PersistMessageModuleOptions<FlightRoot>("Flight"),
            lifetime
        );
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await worker.StartAsync(timeout.Token);
        try
        {
            await lifetimeRead.Task.WaitAsync(timeout.Token);

            await worker.StopAsync(timeout.Token);

            worker.ExecuteTask!.IsCompleted.Should().BeTrue();
            processor.ReceivedCalls().Should().BeEmpty();
        }
        finally
        {
            applicationStarted.Cancel();
        }
    }
}

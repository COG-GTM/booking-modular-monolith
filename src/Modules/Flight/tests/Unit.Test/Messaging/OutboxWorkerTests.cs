using BuildingBlocks.PersistMessageProcessor;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Unit.Test.Messaging;

public class OutboxWorkerTests
{
    [Fact]
    public async Task should_not_poll_the_outbox_until_application_startup_has_completed()
    {
        using var applicationStarted = new CancellationTokenSource();
        var lifetimeRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var polled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStarted.Returns(_ =>
        {
            lifetimeRead.TrySetResult();
            return applicationStarted.Token;
        });
        var processor = Substitute.For<IPersistMessageProcessor>();
        processor
            .ProcessAllAsync(Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                polled.TrySetResult();
                return Task.CompletedTask;
            });
        await using var provider = new ServiceCollection()
            .AddScoped<IPersistMessageProcessor>(_ => processor)
            .BuildServiceProvider();
        using var worker = new PersistMessageBackgroundService(
            NullLogger<PersistMessageBackgroundService>.Instance,
            provider,
            Options.Create(new PersistMessageOptions { Interval = 30 }),
            lifetime
        );
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        await worker.StartAsync(timeout.Token);
        try
        {
            var first = await Task.WhenAny(lifetimeRead.Task, polled.Task).WaitAsync(timeout.Token);
            first.Should().BeSameAs(lifetimeRead.Task);
            polled.Task.IsCompleted.Should().BeFalse();

            applicationStarted.Cancel();

            await polled.Task.WaitAsync(timeout.Token);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }
}

using BuildingBlocks.HealthCheck;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using NSubstitute;
using RabbitMQ.Client;
using Xunit;

namespace Flight.Unit.Test.Common;

public class HealthCheckTests
{
    [Fact]
    public void RegistersRabbitMqCheckWithOnlyAnAspireConnectionString()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:rabbitmq"] = "amqp://localhost:5672" })
            .Build();
        var services = new ServiceCollection();
        services.AddCustomHealthCheck(configuration);

        using var provider = services.BuildServiceProvider();
        var registrations = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;

        Assert.Contains(registrations, check => check.Name == "rabbitmq");
    }

    [Fact]
    public async Task RabbitMqProbesReuseTheHealthConnectionAndDisposeTheirChannels()
    {
        var factory = Substitute.For<IConnectionFactory>();
        var connection = CreateOpenConnection();
        var firstChannel = Substitute.For<IChannel>();
        var secondChannel = Substitute.For<IChannel>();
        connection.CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(firstChannel), Task.FromResult(secondChannel));
        factory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(connection));

        await using (var provider = CreateRabbitMqProvider(factory))
        {
            var checks = provider.GetRequiredService<HealthCheckService>();
            Assert.Equal(HealthStatus.Healthy, (await checks.CheckHealthAsync()).Entries["rabbitmq"].Status);
            Assert.Equal(HealthStatus.Healthy, (await checks.CheckHealthAsync()).Entries["rabbitmq"].Status);

            await factory.Received(1).CreateConnectionAsync(Arg.Any<CancellationToken>());
            await connection.Received(2).CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>());
            await firstChannel.Received(1).DisposeAsync();
            await secondChannel.Received(1).DisposeAsync();
            await connection.DidNotReceive().DisposeAsync();
        }

        await connection.Received(1).DisposeAsync();
    }

    [Fact]
    public async Task RabbitMqConnectionIsDisposedWithTheServiceProviderSynchronously()
    {
        var factory = Substitute.For<IConnectionFactory>();
        var connection = CreateOpenConnection();
        factory.CreateConnectionAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(connection));

        using (var provider = CreateRabbitMqProvider(factory))
        {
            var checks = provider.GetRequiredService<HealthCheckService>();
            Assert.Equal(HealthStatus.Healthy, (await checks.CheckHealthAsync()).Entries["rabbitmq"].Status);
            connection.DidNotReceive().Dispose();
        }

        connection.Received(1).Dispose();
        await connection.DidNotReceive().DisposeAsync();
    }

    [Fact]
    public async Task RabbitMqProbeReplacesAndDisposesAClosedConnection()
    {
        var factory = Substitute.For<IConnectionFactory>();
        var first = CreateOpenConnection();
        var replacement = CreateOpenConnection();
        factory.CreateConnectionAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(first), Task.FromResult(replacement));

        await using (var provider = CreateRabbitMqProvider(factory))
        {
            var checks = provider.GetRequiredService<HealthCheckService>();
            Assert.Equal(HealthStatus.Healthy, (await checks.CheckHealthAsync()).Entries["rabbitmq"].Status);
            first.IsOpen.Returns(false);
            Assert.Equal(HealthStatus.Healthy, (await checks.CheckHealthAsync()).Entries["rabbitmq"].Status);

            await factory.Received(2).CreateConnectionAsync(Arg.Any<CancellationToken>());
            await first.Received(1).DisposeAsync();
            await replacement.Received(1)
                .CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>());
            await replacement.DidNotReceive().DisposeAsync();
        }

        await first.Received(1).DisposeAsync();
        await replacement.Received(1).DisposeAsync();
    }

    [Fact]
    public async Task ConcurrentRabbitMqProbesAwaitOneConnectionAttempt()
    {
        var factory = Substitute.For<IConnectionFactory>();
        var connection = CreateOpenConnection();
        var pendingConnection = new TaskCompletionSource<IConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.CreateConnectionAsync(Arg.Is<CancellationToken>(token => token.CanBeCanceled))
            .Returns(call => pendingConnection.Task.WaitAsync(call.Arg<CancellationToken>()));
        await using var provider = CreateRabbitMqProvider(factory);
        var registrations = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        var rabbit = Assert.Single(registrations, check => check.Name == "rabbitmq");
        var context = new HealthCheckContext { Registration = rabbit };

        var firstProbe = rabbit.Factory(provider).CheckHealthAsync(context);
        var secondProbe = rabbit.Factory(provider).CheckHealthAsync(context);
        try
        {
            Assert.False(firstProbe.IsCompleted);
            Assert.False(secondProbe.IsCompleted);
            await factory.Received(1).CreateConnectionAsync(Arg.Any<CancellationToken>());
        }
        finally
        {
            pendingConnection.TrySetResult(connection);
        }

        Assert.All(await Task.WhenAll(firstProbe, secondProbe), result => Assert.Equal(HealthStatus.Healthy, result.Status));
        await factory.Received(1).CreateConnectionAsync(Arg.Any<CancellationToken>());
        await connection.Received(2).CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ServiceWithoutInfrastructureRegistersOneHealthySelfCheck()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCustomHealthCheck(new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();
        var checks = provider.GetRequiredService<HealthCheckService>();

        var report = await checks.CheckHealthAsync();

        Assert.Equal(HealthStatus.Healthy, report.Status);
        Assert.Equal("self", Assert.Single(report.Entries).Key);
    }

    private static ServiceProvider CreateRabbitMqProvider(IConnectionFactory factory)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:rabbitmq"] = "amqp://localhost:5672" })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCustomHealthCheck(configuration);
        var registration = Assert.Single(services, service => service.ServiceType == typeof(IConnectionFactory));
        Assert.True(registration.IsKeyedService);
        services.AddKeyedSingleton(registration.ServiceKey, (_, _) => factory);
        return services.BuildServiceProvider();
    }

    private static IConnection CreateOpenConnection()
    {
        var connection = Substitute.For<IConnection>();
        connection.IsOpen.Returns(true);
        connection.CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Substitute.For<IChannel>()));
        return connection;
    }
}

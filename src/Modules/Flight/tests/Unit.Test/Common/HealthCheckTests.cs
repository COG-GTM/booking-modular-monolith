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
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:rabbitmq"] = "amqp://localhost:5672" })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCustomHealthCheck(configuration);
        var registration = Assert.Single(services, service => service.ServiceType == typeof(IConnection));
        Assert.True(registration.IsKeyedService);
        Assert.Equal(ServiceLifetime.Singleton, registration.Lifetime);

        var connection = Substitute.For<IConnection>();
        var firstChannel = Substitute.For<IChannel>();
        var secondChannel = Substitute.For<IChannel>();
        connection.CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(firstChannel), Task.FromResult(secondChannel));
        services.AddKeyedSingleton(registration.ServiceKey, (_, _) => connection);

        await using (var provider = services.BuildServiceProvider())
        {
            var checks = provider.GetRequiredService<HealthCheckService>();
            Assert.Equal(HealthStatus.Healthy, (await checks.CheckHealthAsync()).Entries["rabbitmq"].Status);
            Assert.Equal(HealthStatus.Healthy, (await checks.CheckHealthAsync()).Entries["rabbitmq"].Status);

            await connection.Received(2).CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>());
            await firstChannel.Received(1).DisposeAsync();
            await secondChannel.Received(1).DisposeAsync();
            await connection.DidNotReceive().DisposeAsync();
        }

        await connection.Received(1).DisposeAsync();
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
}

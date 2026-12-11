using BuildingBlocks.HealthCheck;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;
using Xunit;

namespace Unit.Test.Messaging;

public class RabbitMqHealthFactoryTests
{
    [Fact]
    public void Explicit_probe_configuration_takes_precedence_over_DI_configuration()
    {
        var explicitConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:rabbitmq"] = "amqp://probe:5679/" }
            )
            .Build();
        var hostConfiguration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:rabbitmq"] = "amqp://host:5672/" }
            )
            .Build();
        var services = new ServiceCollection().AddSingleton<IConfiguration>(hostConfiguration);
        services.AddCustomHealthCheck(explicitConfiguration);

        using var provider = services.BuildServiceProvider();
        var factory = provider.GetRequiredKeyedService<IConnectionFactory>("rabbitmq-health");
        Assert.Equal("probe", factory.Uri.Host);
        Assert.Equal(5679, factory.Uri.Port);
    }

    [Theory]
    [InlineData(null, null, 5672, "/")]
    [InlineData("5679", "", 5679, "/")]
    [InlineData("5679", "booking/tenant test", 5679, "booking/tenant test")]
    public void should_preserve_discrete_broker_settings_in_the_health_check_factory(
        string? port,
        string? virtualHost,
        int expectedPort,
        string expectedVirtualHost
    )
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["HealthOptions:Enabled"] = "true",
                    ["RabbitMqOptions:HostName"] = "broker",
                    ["RabbitMqOptions:Port"] = port,
                    ["RabbitMqOptions:VirtualHost"] = virtualHost,
                    ["RabbitMqOptions:UserName"] = "health@booking",
                    ["RabbitMqOptions:Password"] = "password:/?#",
                }
            )
            .Build();
        var services = new ServiceCollection();
        services.AddCustomHealthCheck(configuration);
        var registration = Assert.Single(services, service => service.ServiceType == typeof(IConnectionFactory));
        Assert.True(registration.IsKeyedService);

        using var provider = services.BuildServiceProvider();
        var factory = Assert.IsType<ConnectionFactory>(
            provider.GetRequiredKeyedService<IConnectionFactory>(registration.ServiceKey)
        );

        Assert.Equal("broker", factory.HostName);
        Assert.Equal(expectedPort, factory.Port);
        Assert.Equal(expectedVirtualHost, factory.VirtualHost);
        Assert.Equal("health@booking", factory.UserName);
        Assert.Equal("password:/?#", factory.Password);
        Assert.False(factory.AutomaticRecoveryEnabled);
    }
}

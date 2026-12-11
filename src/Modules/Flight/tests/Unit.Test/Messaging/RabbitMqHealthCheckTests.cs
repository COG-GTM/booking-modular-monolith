using System.Net;
using System.Net.Sockets;
using BuildingBlocks.HealthCheck;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Xunit;

namespace Unit.Test.Messaging;

public class RabbitMqHealthCheckTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task should_probe_the_aspire_broker_only_when_its_connection_string_is_non_empty(bool? configureAspire)
    {
        using var aspireBroker = new TcpListener(IPAddress.Loopback, 0);
        using var optionsBroker = new TcpListener(IPAddress.Loopback, 0);
        aspireBroker.Start();
        optionsBroker.Start();

        var values = new Dictionary<string, string?>
        {
            ["HealthOptions:Enabled"] = "true",
            ["RabbitMqOptions:HostName"] = IPAddress.Loopback.ToString(),
            ["RabbitMqOptions:Port"] = ((IPEndPoint)optionsBroker.LocalEndpoint).Port.ToString(),
            ["RabbitMqOptions:VirtualHost"] = "booking/tenant",
        };

        if (configureAspire.HasValue)
        {
            values["ConnectionStrings:rabbitmq"] = configureAspire.Value
                ? $"amqp://{aspireBroker.LocalEndpoint}/aspire"
                : string.Empty;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(configuration);
        services.AddCustomHealthCheck();

        await using var provider = services.BuildServiceProvider();
        var registrations = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations;
        var registration = Assert.Single(registrations, r => r.Name == "rabbitmq");
        var healthCheck = registration.Factory(provider);

        var aspireConnection = aspireBroker.AcceptTcpClientAsync();
        var optionsConnection = optionsBroker.AcceptTcpClientAsync();
        var timeout = TimeSpan.FromSeconds(10);
        var probe = healthCheck.CheckHealthAsync(new HealthCheckContext { Registration = registration });
        var first = await Task.WhenAny(aspireConnection, optionsConnection, probe).WaitAsync(timeout);
        if (first == probe)
            Assert.Fail($"The health check completed without reaching either broker: {(await probe).Exception}");

        (await (Task<TcpClient>)first).Dispose();
        await probe.WaitAsync(timeout);

        Assert.Same(configureAspire == true ? aspireConnection : optionsConnection, first);
    }
}

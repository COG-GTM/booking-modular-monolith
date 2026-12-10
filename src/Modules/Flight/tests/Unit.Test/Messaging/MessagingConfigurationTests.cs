using System.Text.Json;
using BuildingBlocks.MassTransit;
using FluentAssertions;
using MassTransit;
using MassTransit.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using RabbitMQ.Client;
using Xunit;

namespace Unit.Test.Messaging;

public class MessagingConfigurationTests
{
    [Theory]
    [InlineData(null, null, "configured-broker", "rabbitmq", 5679, "/tenant")]
    [InlineData(
        "RabbitMq",
        "amqp://user:password@aspire-broker:5680/aspire",
        "aspire-broker",
        "rabbitmq",
        5680,
        "/aspire"
    )]
    [InlineData("InMemory", null, null, "loopback", null, null)]
    public async Task should_select_the_configured_transport_and_broker_address(
        string? transport,
        string? connectionString,
        string? expectedHost,
        string expectedScheme,
        int? expectedPort,
        string? expectedPath
    )
    {
        var values = new Dictionary<string, string?>
        {
            ["RabbitMqOptions:HostName"] = "configured-broker",
            ["RabbitMqOptions:Port"] = "5679",
            ["RabbitMqOptions:VirtualHost"] = "tenant",
            ["RabbitMqOptions:UserName"] = "user",
            ["RabbitMqOptions:Password"] = "password",
        };

        if (transport is not null)
            values["MassTransitOptions:Transport"] = transport;
        if (connectionString is not null)
            values["ConnectionStrings:rabbitmq"] = connectionString;

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(configuration);
        var environment = Substitute.For<IWebHostEnvironment>();
        environment.EnvironmentName.Returns("test");
        services.AddCustomMassTransit(environment, configuration);

        await using var provider = services.BuildServiceProvider();
        var address = provider.GetRequiredService<IBus>().Address;

        provider.GetRequiredService<ITestHarness>().Should().NotBeNull();
        address.Scheme.Should().Be(expectedScheme);
        if (expectedHost is not null)
        {
            address.Host.Should().Be(expectedHost);
            address.Port.Should().Be(expectedPort!.Value);
            address.AbsolutePath.Should().StartWith(expectedPath + "/");
        }
    }

    [Fact]
    public async Task should_use_the_host_rabbitmq_connection_string_for_the_transport_first_overload()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:rabbitmq"] = "amqp://user:password@aspire-broker:5680/aspire",
                }
            )
            .Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(configuration);
        var environment = Substitute.For<IWebHostEnvironment>();
        environment.EnvironmentName.Returns("test");
        services.AddCustomMassTransit(environment, TransportType.RabbitMq, typeof(MessagingConfigurationTests).Assembly);

        await using var provider = services.BuildServiceProvider();
        var address = provider.GetRequiredService<IBus>().Address;

        address.Host.Should().Be("aspire-broker");
        address.Port.Should().Be(5680);
        address.AbsolutePath.Should().StartWith("/aspire/");
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("false", false)]
    public async Task should_register_the_module_endpoint_only_when_background_processing_is_enabled(
        string? backgroundProcessing,
        bool expectedRegistered
    )
    {
        var values = new Dictionary<string, string?> { ["MassTransitOptions:Transport"] = "InMemory" };
        if (backgroundProcessing is not null)
            values["Modules:BookingService:BackgroundProcessingEnabled"] = backgroundProcessing;

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(configuration);
        var environment = Substitute.For<IWebHostEnvironment>();
        environment.EnvironmentName.Returns("test");
        var testAssembly = typeof(DemoEventConsumer).Assembly;
        var module = new MessagingModule("BookingService", testAssembly, testAssembly);
        services.AddCustomMassTransit(environment, configuration, module);

        services.Count(d => d.ServiceType == typeof(DemoEventConsumer)).Should().Be(expectedRegistered ? 1 : 0);

        await using var provider = services.BuildServiceProvider();
        var topology = JsonSerializer.Serialize(provider.GetRequiredService<IBus>().GetProbeResult().Results);
        topology.Contains("booking-service-demo-event", StringComparison.Ordinal).Should().Be(expectedRegistered);
    }

    [Theory]
    [InlineData(null, null, 5672, "/")]
    [InlineData(5679, "booking/tenant test", 5679, "booking/tenant test")]
    public void should_build_a_health_check_uri_that_preserves_credentials_and_virtual_host(
        int? configuredPort,
        string? configuredVirtualHost,
        int expectedPort,
        string expectedVirtualHost
    )
    {
        var options = new RabbitMqOptions
        {
            HostName = "broker",
            Port = (ushort?)configuredPort,
            VirtualHost = configuredVirtualHost ?? "/",
            UserName = "health@booking",
            Password = "password:/?#",
        };

        var connectionFactory = new ConnectionFactory { Uri = options.GetAmqpUri() };

        connectionFactory.HostName.Should().Be("broker");
        connectionFactory.Port.Should().Be(expectedPort);
        connectionFactory.VirtualHost.Should().Be(expectedVirtualHost);
        connectionFactory.UserName.Should().Be(options.UserName);
        connectionFactory.Password.Should().Be(options.Password);
    }

    [Fact]
    public async Task should_wait_for_the_bus_to_start_in_the_application_host()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection().AddLogging().AddSingleton<IConfiguration>(configuration);
        var environment = Substitute.For<IWebHostEnvironment>();
        environment.EnvironmentName.Returns("Production");
        services.AddCustomMassTransit(environment, configuration);

        await using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<IOptions<MassTransitHostOptions>>().Value.WaitUntilStarted.Should().BeTrue();
    }

    public record DemoEvent;

    public class DemoEventConsumer : IConsumer<DemoEvent>
    {
        public Task Consume(ConsumeContext<DemoEvent> context) => Task.CompletedTask;
    }
}

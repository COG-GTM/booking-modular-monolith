using BuildingBlocks.EventStoreDB;
using BuildingBlocks.EventStoreDB.Subscriptions;
using BuildingBlocks.MassTransit;
using FluentAssertions;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using Xunit;

namespace Unit.Test.Persistence;

public class BackgroundProcessingCutoverTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public void should_respect_consumer_module_switch_when_other_assemblies_remain_enabled(
        string? moduleEnabled,
        bool expectedRegistration
    )
    {
        var assembly = typeof(CutoverProbeConsumer).Assembly;
        var settings = new Dictionary<string, string?> { ["Modules:Other:BackgroundProcessingEnabled"] = "false" };
        if (moduleEnabled is not null)
            settings[$"Modules:{assembly.GetName().Name}:BackgroundProcessingEnabled"] = moduleEnabled;

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var environment = Substitute.For<IWebHostEnvironment>();
        environment.EnvironmentName.Returns("test");
        var services = new ServiceCollection();

        services.AddCustomMassTransit(
            environment,
            TransportType.InMemory,
            configuration,
            assembly,
            typeof(TransportType).Assembly
        );

        services.Any(service => service.ServiceType == typeof(CutoverProbeConsumer)).Should().Be(expectedRegistration);
    }

    [Fact]
    public void should_not_discover_consumers_when_all_module_assemblies_are_disabled()
    {
        var assemblies = new[] { typeof(CutoverProbeConsumer).Assembly, typeof(TransportType).Assembly };
        var settings = assemblies.ToDictionary(
            assembly => $"Modules:{assembly.GetName().Name}:BackgroundProcessingEnabled",
            _ => (string?)"false"
        );
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var environment = Substitute.For<IWebHostEnvironment>();
        environment.EnvironmentName.Returns("test");
        var services = new ServiceCollection();

        services.AddCustomMassTransit(environment, TransportType.InMemory, configuration, assemblies);

        services.Any(service => service.ServiceType == typeof(CutoverProbeConsumer)).Should().BeFalse();
        services.Any(service => service.ServiceType == typeof(IBus)).Should().BeTrue();
    }

    [Fact]
    public async Task should_complete_disabled_booking_worker_without_resolving_event_store_subscription()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["Modules:Booking:BackgroundProcessingEnabled"] = "false" }
            )
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddTransient<EventStoreDBSubscriptionToAll>(_ =>
            throw new InvalidOperationException("A disabled worker must not resolve the subscription.")
        );
        services.AddEventStoreDBSubscriptionToAll(moduleName: "Booking");

        await using var provider = services.BuildServiceProvider();
        var worker = Assert.IsAssignableFrom<BackgroundService>(Assert.Single(provider.GetServices<IHostedService>()));
        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
    }
}

public sealed record CutoverProbeEvent;

public sealed class CutoverProbeConsumer : IConsumer<CutoverProbeEvent>
{
    public Task Consume(ConsumeContext<CutoverProbeEvent> context) => Task.CompletedTask;
}

using BuildingBlocks.EFCore;
using BuildingBlocks.Mongo;
using BuildingBlocks.PersistMessageProcessor;
using Flight;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;
using EFCoreExtensions = BuildingBlocks.EFCore.Extensions;
using MongoExtensions = BuildingBlocks.Mongo.Extensions;
using PersistExtensions = BuildingBlocks.PersistMessageProcessor.Extensions;

namespace Unit.Test.Persistence;

public class PersistenceIsolationTests
{
    [Fact]
    public void ResolvePostgresConnectionString_should_prefer_per_service_ConnectionStrings_over_legacy_and_root()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["PostgresOptions:ConnectionString"] = "Server=root;Database=shared",
                    ["PostgresOptions:ConnectionString:Flight"] = "Server=legacy;Database=flight_legacy",
                    ["PostgresOptions:ConnectionStrings:Flight"] = "Server=svc;Database=flight_isolated",
                }
            )
            .Build();

        var resolved = EFCoreExtensions.ResolvePostgresConnectionString(config, "Flight");
        resolved.Should().Be("Server=svc;Database=flight_isolated");
    }

    [Fact]
    public void ResolvePersistMessageConnectionString_should_resolve_per_module_store_and_avoid_shared_fallback_when_configured()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["PersistMessageOptions:ConnectionString"] = "Server=shared;Database=persist_message",
                    ["PersistMessageOptions:ConnectionStrings:Flight"] = "Server=svc;Database=flight_db",
                    ["PostgresOptions:ConnectionStrings:Passenger"] = "Server=svc;Database=passenger_db",
                }
            )
            .Build();

        PersistExtensions.ResolvePersistMessageConnectionString(config, "Flight")
            .Should()
            .Be("Server=svc;Database=flight_db");

        // When no explicit PersistMessageOptions entry exists for Passenger, falls back to Passenger's own DB
        PersistExtensions.ResolvePersistMessageConnectionString(config, "Passenger")
            .Should()
            .Be("Server=svc;Database=passenger_db");
    }

    [Fact]
    public void ResolveMongoOptions_should_partition_database_name_per_module()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["MongoOptions:ConnectionString"] = "mongodb://localhost:27017",
                    ["MongoOptions:DatabaseName"] = "booking_modular_monolith_read",
                    ["MongoOptions:Services:Flight:DatabaseName"] = "flight_read",
                }
            )
            .Build();

        var flightOptions = MongoExtensions.ResolveMongoOptions(config, "Flight");
        flightOptions.DatabaseName.Should().Be("flight_read");
        flightOptions.ConnectionString.Should().Be("mongodb://localhost:27017");

        // Module without explicit Services entry defaults to <module>_read instead of shared DB
        var bookingOptions = MongoExtensions.ResolveMongoOptions(config, "Booking");
        bookingOptions.DatabaseName.Should().Be("booking_read");
    }

    [Fact]
    public async Task PersistMessageBackgroundService_should_skip_processing_when_module_switch_is_disabled()
    {
        var processor = Substitute.For<IPersistMessageProcessor<FlightRoot>>();
        var services = new ServiceCollection();
        services.AddScoped(_ => processor);
        using var provider = services.BuildServiceProvider();

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Modules:Flight:BackgroundProcessingEnabled"] = "false",
                }
            )
            .Build();

        var worker = new PersistMessageBackgroundService<FlightRoot>(
            NullLogger<PersistMessageBackgroundService<FlightRoot>>.Instance,
            provider,
            Options.Create(new PersistMessageOptions { Enabled = true, Interval = 1 }),
            config,
            new PersistMessageModuleOptions<FlightRoot>("Flight")
        );

        await worker.StartAsync(CancellationToken.None);
        await Task.Delay(50);
        await worker.StopAsync(CancellationToken.None);

        await processor.DidNotReceive().ProcessAllAsync(Arg.Any<CancellationToken>());
    }
}

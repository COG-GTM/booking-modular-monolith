using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Xunit;
using EFCoreExtensions = BuildingBlocks.EFCore.Extensions;
using MongoExtensions = BuildingBlocks.Mongo.Extensions;
using PersistExtensions = BuildingBlocks.PersistMessageProcessor.Extensions;

namespace Unit.Test.Persistence;

public class PersistenceConnectionOverrideTests
{
    [Fact]
    public void ResolvePostgresConnectionString_should_prefer_aspire_when_a_legacy_override_is_also_set()
    {
        var config = BuildConfiguration(
            new()
            {
                ["ConnectionStrings:flight"] = "Host=aspire;Database=flight",
                ["PostgresOptions:ConnectionString:Flight"] = "Host=legacy;Database=flight",
            }
        );

        EFCoreExtensions.ResolvePostgresConnectionString(config, "Flight").Should().Be("Host=aspire;Database=flight");
    }

    [Theory]
    [InlineData(
        "Host=dedicated;Database=flight_outbox",
        "Host=aspire;Database=flight",
        "Host=dedicated;Database=flight_outbox"
    )]
    [InlineData(null, "Host=aspire;Database=flight", "Host=aspire;Database=flight")]
    [InlineData(null, null, "Host=legacy;Database=flight_outbox")]
    public void ResolvePersistMessageConnectionString_should_prefer_dedicated_aspire_then_module_aspire_then_legacy(
        string? dedicatedAspire,
        string? moduleAspire,
        string expected
    )
    {
        var config = BuildConfiguration(
            new()
            {
                ["ConnectionStrings:flight-persist-message"] = dedicatedAspire,
                ["ConnectionStrings:flight"] = moduleAspire,
                ["PersistMessageOptions:ConnectionString:Flight"] = "Host=legacy;Database=flight_outbox",
                ["PersistMessageOptions:ConnectionStrings:Flight"] = "Host=compose;Database=flight",
            }
        );

        PersistExtensions.ResolvePersistMessageConnectionString(config, "Flight").Should().Be(expected);
    }

    [Theory]
    [InlineData("mongodb://flight:27017", "mongodb://aspire:27017", "mongodb://flight:27017")]
    [InlineData(null, "mongodb://aspire:27017", "mongodb://aspire:27017")]
    [InlineData(null, null, "mongodb://legacy:27017")]
    public void ResolveMongoOptions_should_prefer_module_aspire_then_shared_aspire_then_legacy_module_override(
        string? moduleAspire,
        string? sharedAspire,
        string expected
    )
    {
        var config = BuildConfiguration(
            new()
            {
                ["ConnectionStrings:flight-mongo"] = moduleAspire,
                ["ConnectionStrings:mongo"] = sharedAspire,
                ["MongoOptions:Services:Flight:ConnectionString"] = "mongodb://legacy:27017",
                ["MongoOptions:Services:Flight:DatabaseName"] = "flight_read",
                ["MongoOptions:ConnectionString"] = "mongodb://root:27017",
            }
        );

        var options = MongoExtensions.ResolveMongoOptions(config, "Flight");

        options.ConnectionString.Should().Be(expected);
        options.DatabaseName.Should().Be("flight_read");
    }

    [Theory]
    [InlineData("Flight", "flight_read")]
    [InlineData("Passenger", "passenger_read")]
    [InlineData("Booking", "booking_read")]
    public void Api_appsettings_should_allow_overriding_the_root_mongo_connection_for_each_read_database(
        string module,
        string database
    )
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "booking-modular-monolith.sln")))
        {
            directory =
                directory.Parent ?? throw new InvalidOperationException("Could not locate the repository root.");
        }

        const string rootOverride = "mongodb://configured:27017";
        var config = new ConfigurationBuilder()
            .SetBasePath(directory.FullName)
            .AddJsonFile("src/Api/src/appsettings.json")
            .AddInMemoryCollection(new Dictionary<string, string?> { ["MongoOptions:ConnectionString"] = rootOverride })
            .Build();

        var options = MongoExtensions.ResolveMongoOptions(config, module);

        options.ConnectionString.Should().Be(rootOverride);
        options.DatabaseName.Should().Be(database);
    }

    private static IConfiguration BuildConfiguration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}

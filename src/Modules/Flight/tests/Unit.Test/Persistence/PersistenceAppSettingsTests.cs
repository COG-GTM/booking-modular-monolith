using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;
using EFCoreExtensions = BuildingBlocks.EFCore.Extensions;
using PersistExtensions = BuildingBlocks.PersistMessageProcessor.Extensions;

namespace Unit.Test.Persistence;

public class PersistenceAppSettingsTests
{
    [Theory]
    [InlineData("Flight", "flight_modular_monolith")]
    [InlineData("Identity", "identity_modular_monolith")]
    [InlineData("Passenger", "passenger_modular_monolith")]
    public void Api_appsettings_should_use_the_domain_connection_for_the_module_outbox(string module, string database)
    {
        var config = LoadApiAppSettings();

        var outbox = PersistExtensions.ResolvePersistMessageConnectionString(config, module);

        config[$"PersistMessageOptions:ConnectionStrings:{module}"].Should().BeNull();
        outbox.Should().Be(EFCoreExtensions.ResolvePostgresConnectionString(config, module));
        new NpgsqlConnectionStringBuilder(outbox).Database.Should().Be(database);
    }

    [Fact]
    public void Api_appsettings_should_use_the_dedicated_connection_for_the_booking_outbox()
    {
        var config = LoadApiAppSettings();

        var outbox = PersistExtensions.ResolvePersistMessageConnectionString(config, "Booking");

        outbox.Should().Be(config["PersistMessageOptions:ConnectionStrings:Booking"]);
        new NpgsqlConnectionStringBuilder(outbox).Database.Should().Be("booking_persist_message");
    }

    private static IConfiguration LoadApiAppSettings()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "booking-modular-monolith.sln")))
        {
            directory =
                directory.Parent ?? throw new InvalidOperationException("Could not locate the repository root.");
        }

        return new ConfigurationBuilder()
            .SetBasePath(directory.FullName)
            .AddJsonFile("src/Api/src/appsettings.json")
            .Build();
    }
}

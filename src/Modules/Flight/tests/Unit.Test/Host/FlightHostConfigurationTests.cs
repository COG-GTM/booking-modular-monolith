using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;
using EFCoreExtensions = BuildingBlocks.EFCore.Extensions;
using PersistExtensions = BuildingBlocks.PersistMessageProcessor.Extensions;

namespace Unit.Test.Host;

public class FlightHostConfigurationTests
{
    [Fact]
    public void Flight_host_appsettings_should_isolate_postgres_outbox_and_mongo_stores_from_monolith()
    {
        var hostConfig = LoadAppSettings("src/Modules/Flight/Host/appsettings.json");
        var apiConfig = LoadAppSettings("src/Api/src/appsettings.json");

        var hostPostgres = EFCoreExtensions.ResolvePostgresConnectionString(hostConfig, "Flight");
        var apiPostgres = EFCoreExtensions.ResolvePostgresConnectionString(apiConfig, "Flight");
        var hostOutbox = PersistExtensions.ResolvePersistMessageConnectionString(hostConfig, "Flight");

        var hostPgBuilder = new NpgsqlConnectionStringBuilder(hostPostgres);
        var apiPgBuilder = new NpgsqlConnectionStringBuilder(apiPostgres);

        hostPgBuilder.Database.Should().Be("flight_service");
        hostPgBuilder.Username.Should().Be("flight_service_user");
        hostPgBuilder.Database.Should().NotBe(apiPgBuilder.Database);
        hostPgBuilder.Username.Should().NotBe(apiPgBuilder.Username);

        hostConfig["PersistMessageOptions:ConnectionStrings:Flight"].Should().BeNull();
        hostOutbox.Should().Be(hostPostgres);

        var hostMongoDb = hostConfig["MongoOptions:Services:Flight:DatabaseName"];
        var apiMongoDb = apiConfig["MongoOptions:Services:Flight:DatabaseName"];
        hostMongoDb.Should().Be("flight_service_read");
        hostMongoDb.Should().NotBe(apiMongoDb);
    }

    [Fact]
    public void Flight_host_appsettings_should_configure_separate_http1_and_grpc_http2_endpoints_and_defaults()
    {
        var hostConfig = LoadAppSettings("src/Modules/Flight/Host/appsettings.json");

        hostConfig["Kestrel:Endpoints:Http:Url"].Should().Be("http://localhost:5200");
        hostConfig["Kestrel:Endpoints:Http:Protocols"].Should().Be("Http1");
        hostConfig["Kestrel:Endpoints:Grpc:Url"].Should().Be("http://localhost:5201");
        hostConfig["Kestrel:Endpoints:Grpc:Protocols"].Should().Be("Http2");

        hostConfig.GetValue<bool>("Modules:Flight:BackgroundProcessingEnabled").Should().BeTrue();
        hostConfig.GetValue<bool>("PersistMessageOptions:Enabled").Should().BeTrue();
        hostConfig.GetValue<bool>("HealthOptions:Enabled").Should().BeTrue();
        hostConfig["MassTransitOptions:Transport"].Should().Be("RabbitMq");
        hostConfig.GetValue<bool>("ObservabilityOptions:UsePrometheusExporter").Should().BeTrue();
    }

    private static IConfiguration LoadAppSettings(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "booking-modular-monolith.sln")))
        {
            directory =
                directory.Parent ?? throw new InvalidOperationException("Could not locate the repository root.");
        }

        return new ConfigurationBuilder().SetBasePath(directory.FullName).AddJsonFile(relativePath).Build();
    }
}

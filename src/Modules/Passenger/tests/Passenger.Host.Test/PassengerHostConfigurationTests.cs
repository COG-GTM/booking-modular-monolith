using Microsoft.Extensions.Configuration;
using Npgsql;
using Xunit;
using EFCoreExtensions = BuildingBlocks.EFCore.Extensions;
using MongoExtensions = BuildingBlocks.Mongo.Extensions;
using PersistExtensions = BuildingBlocks.PersistMessageProcessor.Extensions;

namespace Passenger.Host.Test;

public sealed class PassengerHostConfigurationTests
{
    [Theory]
    [InlineData("Http", 5200, "Http1")]
    [InlineData("Grpc", 5201, "Http2")]
    public void Uses_separate_rest_and_grpc_listeners(string endpoint, int port, string protocols)
    {
        var configuration = LoadHostConfiguration();
        var listener = configuration.GetSection($"Kestrel:Endpoints:{endpoint}");

        Assert.Equal(port, new Uri(listener["Url"]!).Port);
        Assert.Equal(protocols, listener["Protocols"]);
    }

    [Fact]
    public void Defaults_to_passenger_owned_domain_outbox_and_read_stores()
    {
        var configuration = LoadHostConfiguration();

        var domain = EFCoreExtensions.ResolvePostgresConnectionString(configuration, "Passenger");
        var outbox = PersistExtensions.ResolvePersistMessageConnectionString(configuration, "Passenger");
        var readStore = MongoExtensions.ResolveMongoOptions(configuration, "Passenger");

        Assert.Equal("passenger_service", new NpgsqlConnectionStringBuilder(domain).Database);
        Assert.Equal("passenger_service_user", new NpgsqlConnectionStringBuilder(domain).Username);
        Assert.Equal(domain, outbox);
        Assert.Equal("passenger_service_read", readStore.DatabaseName);
        Assert.True(configuration.GetValue<bool>("PersistMessageOptions:Enabled"));
    }

    private static IConfiguration LoadHostConfiguration() =>
        new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json").Build();
}

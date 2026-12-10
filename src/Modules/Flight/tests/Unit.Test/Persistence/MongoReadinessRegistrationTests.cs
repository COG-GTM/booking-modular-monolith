using System.Collections.Generic;
using BuildingBlocks.Mongo;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;
using Xunit;

namespace Unit.Test.Persistence;

public class MongoReadinessRegistrationTests
{
    [Fact]
    public void Probe_reuses_its_module_database_across_scopes()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["MongoOptions:ConnectionString"] = "mongodb://localhost:27017",
                    ["MongoOptions:Services:Flight:DatabaseName"] = "flight_probe",
                }
            )
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddHealthChecks().AddModuleMongoReadiness("Flight", "flight-grpc-mongo", "flight.FlightGrpcService");
        using var provider = services.BuildServiceProvider();
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        var database = first.ServiceProvider.GetRequiredKeyedService<IMongoDatabase>("flight-grpc-mongo");
        Assert.Same(database, second.ServiceProvider.GetRequiredKeyedService<IMongoDatabase>("flight-grpc-mongo"));
        Assert.Equal("flight_probe", database.DatabaseNamespace.DatabaseName);
    }
}

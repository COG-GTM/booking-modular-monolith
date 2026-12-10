using BuildingBlocks.Core;
using BuildingBlocks.EFCore;
using BuildingBlocks.Mapster;
using BuildingBlocks.Mongo;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.Web;
using Flight.Data;
using Flight.Data.Seed;
using Flight.GrpcServer.Services;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Flight.Extensions.Infrastructure;

public static class InfrastructureExtensions
{
    public static WebApplicationBuilder AddFlightModules(this WebApplicationBuilder builder)
    {
        builder.AddMinimalEndpoints(assemblies: typeof(FlightRoot).Assembly);
        builder.Services.AddValidatorsFromAssembly(typeof(FlightRoot).Assembly);
        builder.Services.AddCustomMapster(typeof(FlightRoot).Assembly);
        builder.AddCustomDbContext<FlightDbContext>(nameof(Flight));
        builder.AddPersistMessageProcessor<FlightRoot>(nameof(Flight));
        builder.Services.AddModuleEventDispatcher<FlightRoot, FlightEventMapper>();
        builder.Services.AddDataSeeder<FlightDbContext, FlightDataSeeder>();
        builder.AddMongoDbContext<FlightReadDbContext>(nameof(Flight));

        var grpcService = FlightReflection.Descriptor.Services[0].FullName;
        builder
            .Services.AddHealthChecks()
            .AddModuleMongoReadiness(nameof(Flight), "flight-grpc-mongo", grpcService)
            .AddNpgSql(
                sp => sp.GetRequiredService<FlightDbContext>().Database.GetDbConnection().ConnectionString,
                name: "flight-grpc-postgres",
                tags: [grpcService, "ready"],
                timeout: TimeSpan.FromSeconds(2)
            );
        builder.Services.AddGrpcHealthChecks(options =>
            options.Services.Map(grpcService, check => check.Tags.Contains(grpcService))
        );

        builder.Services.AddCustomMediatR();

        return builder;
    }

    public static WebApplication UseFlightModules(this WebApplication app)
    {
        app.UseMigration<FlightDbContext>();
        app.UsePersistMessageMigration<FlightRoot>();
        app.MapGrpcService<FlightGrpcServices>();

        return app;
    }
}

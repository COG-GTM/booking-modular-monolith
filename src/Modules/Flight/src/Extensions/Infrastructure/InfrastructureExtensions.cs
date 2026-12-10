using BuildingBlocks.EFCore;
using BuildingBlocks.Mapster;
using BuildingBlocks.Mongo;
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
        builder.Services.AddScoped<FlightEventMapper>();
        builder.AddMinimalEndpoints(assemblies: typeof(FlightRoot).Assembly);
        builder.Services.AddValidatorsFromAssembly(typeof(FlightRoot).Assembly);
        builder.Services.AddCustomMapster(typeof(FlightRoot).Assembly);
        builder.AddCustomDbContext<FlightDbContext>(nameof(Flight));
        builder.Services.AddScoped<IDataSeeder, FlightDataSeeder>();
        builder.AddMongoDbContext<FlightReadDbContext>();

        var grpcService = FlightReflection.Descriptor.Services[0].FullName;
        builder.Services.AddHealthChecks()
            .AddMongoDb(sp => sp.GetRequiredService<FlightReadDbContext>().Database,
                name: "flight-grpc-mongo", tags: [grpcService], timeout: TimeSpan.FromSeconds(2))
            .AddNpgSql(sp => sp.GetRequiredService<FlightDbContext>().Database.GetDbConnection().ConnectionString,
                name: "flight-grpc-postgres", tags: [grpcService], timeout: TimeSpan.FromSeconds(2));
        builder.Services.AddGrpcHealthChecks(options =>
            options.Services.Map(grpcService, check => check.Tags.Contains(grpcService)));

        builder.Services.AddCustomMediatR();

        return builder;
    }


    public static WebApplication UseFlightModules(this WebApplication app)
    {
        app.UseMigration<FlightDbContext>();
        app.MapGrpcService<FlightGrpcServices>();

        return app;
    }
}
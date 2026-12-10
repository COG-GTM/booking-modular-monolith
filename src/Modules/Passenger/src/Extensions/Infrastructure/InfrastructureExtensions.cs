using BuildingBlocks.Core;
using BuildingBlocks.EFCore;
using BuildingBlocks.Mapster;
using BuildingBlocks.Mongo;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.Web;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Passenger.Data;
using Passenger.GrpcServer.Services;

namespace Passenger.Extensions.Infrastructure;

public static class InfrastructureExtensions
{
    public static WebApplicationBuilder AddPassengerModules(this WebApplicationBuilder builder)
    {
        builder.AddMinimalEndpoints(assemblies: typeof(PassengerRoot).Assembly);
        builder.Services.AddValidatorsFromAssembly(typeof(PassengerRoot).Assembly);
        builder.Services.AddCustomMapster(typeof(PassengerRoot).Assembly);
        builder.AddCustomDbContext<PassengerDbContext>(nameof(Passenger));
        builder.AddPersistMessageProcessor<PassengerRoot>(nameof(Passenger));
        builder.Services.AddModuleEventDispatcher<PassengerRoot, PassengerEventMapper>();
        builder.AddMongoDbContext<PassengerReadDbContext>(nameof(Passenger));

        var grpcService = PassengerReflection.Descriptor.Services[0].FullName;
        builder
            .Services.AddHealthChecks()
            .AddMongoDb(
                sp => sp.GetRequiredService<PassengerReadDbContext>().Database,
                name: "passenger-grpc-mongo",
                tags: [grpcService],
                timeout: TimeSpan.FromSeconds(2)
            );
        builder.Services.AddGrpcHealthChecks(options =>
            options.Services.Map(grpcService, check => check.Tags.Contains(grpcService))
        );

        builder.Services.AddCustomMediatR();

        return builder;
    }

    public static WebApplication UsePassengerModules(this WebApplication app)
    {
        app.UseMigration<PassengerDbContext>();
        app.UsePersistMessageMigration<PassengerRoot>();
        app.MapGrpcService<PassengerGrpcServices>();

        return app;
    }
}

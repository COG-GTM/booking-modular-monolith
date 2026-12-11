using Booking.Data;
using BuildingBlocks.Core;
using BuildingBlocks.EventStoreDB;
using BuildingBlocks.Mapster;
using BuildingBlocks.Mongo;
using BuildingBlocks.Web;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Booking.Extensions.Infrastructure;

public static class InfrastructureExtensions
{
    public static WebApplicationBuilder AddBookingModules(this WebApplicationBuilder builder)
    {
        builder.AddMinimalEndpoints(assemblies: typeof(BookingRoot).Assembly);
        builder.Services.AddValidatorsFromAssembly(typeof(BookingRoot).Assembly);
        builder.Services.AddCustomMapster(typeof(BookingRoot).Assembly);
        builder.Services.AddModuleEventDispatcher<BookingRoot, BookingEventMapper>();
        builder.AddMongoDbContext<BookingReadDbContext>(nameof(Booking));

        // ref: https://github.com/oskardudycz/EventSourcing.NetCore/tree/main/Sample/EventStoreDB/ECommerce
        builder
            .Services.AddEventStore(builder.Configuration, typeof(BookingRoot).Assembly)
            .AddEventStoreDBSubscriptionToAll(moduleName: nameof(Booking));

        if (
            !string.IsNullOrWhiteSpace(
                builder.Configuration.GetConnectionString("eventstore")
                    ?? builder.Configuration[
                        $"{nameof(EventStoreOptions)}:{nameof(EventStoreOptions.ConnectionString)}"
                    ]
            )
        )
        {
#pragma warning disable EXTEXP0001
            builder.Services.AddHttpClient<EventStoreHttpHealthCheck>().RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
            builder
                .Services.AddHealthChecks()
                .AddCheck<EventStoreHttpHealthCheck>(
                    "booking-eventstore",
                    tags: ["booking-ready", "ready"],
                    timeout: TimeSpan.FromSeconds(2)
                );
        }

        builder.Services.AddGrpcClients();

        builder.Services.AddCustomMediatR();

        return builder;
    }

    public static WebApplication UseBookingModules(this WebApplication app, bool includeHostReadiness = false)
    {
        app.Services.GetService<IModuleOutboxMigration<BookingRoot>>()?.Apply(app, ensureDatabaseCreated: true);

        app.MapHealthChecks(
            "/health/ready",
            new HealthCheckOptions
            {
                Predicate = check =>
                    check.Tags.Contains("booking-ready") || (includeHostReadiness && check.Tags.Contains("ready")),
            }
        );

        return app;
    }
}

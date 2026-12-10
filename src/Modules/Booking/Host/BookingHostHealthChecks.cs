using BuildingBlocks.Mongo;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Booking.Host;

internal static class BookingHostHealthChecks
{
    public static void AddBookingHostReadiness(this IServiceCollection services)
    {
#pragma warning disable EXTEXP0001
        services.AddHttpClient<EventStoreHttpHealthCheck>().RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
        services
            .AddHealthChecks()
            .AddModuleMongoReadiness(nameof(Booking), "booking-mongo", "booking-ready")
            .AddNpgSql(
                provider =>
                    BuildingBlocks.PersistMessageProcessor.Extensions.ResolvePersistMessageConnectionString(
                        provider.GetRequiredService<IConfiguration>(),
                        nameof(Booking)
                    ) ?? throw new InvalidOperationException("The Booking outbox connection string is required."),
                name: "booking-outbox",
                tags: ["booking-ready", "ready"],
                timeout: TimeSpan.FromSeconds(2)
            )
            .AddCheck<EventStoreHttpHealthCheck>(
                "booking-eventstore",
                tags: ["booking-ready", "ready"],
                timeout: TimeSpan.FromSeconds(2)
            );
    }
}

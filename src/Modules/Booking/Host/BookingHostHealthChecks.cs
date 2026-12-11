using BuildingBlocks.Mongo;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Booking.Host;

internal static class BookingHostHealthChecks
{
    public static void AddBookingHostReadiness(this IServiceCollection services)
    {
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
            );
    }
}

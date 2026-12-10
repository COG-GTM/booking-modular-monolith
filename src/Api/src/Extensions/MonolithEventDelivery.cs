using Booking;
using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.Core;
using BuildingBlocks.Core.Event;
using Flight;
using Identity;
using Passenger;

namespace Api.Extensions;

internal sealed class MonolithEventDelivery(IServiceProvider services) : IEventDelivery
{
    public Task PublishAsync(MessageEnvelope message, CancellationToken cancellationToken)
        => ResolveDelivery(message.Message!.GetType()).PublishAsync(message, cancellationToken);

    public Task ScheduleAsync(IInternalCommand command, CancellationToken cancellationToken)
        => ResolveDelivery(command.GetType()).ScheduleAsync(command, cancellationToken);

    private IEventDelivery ResolveDelivery(Type messageType)
    {
        var ownerType = messageType.IsGenericType && messageType.GetGenericTypeDefinition() == typeof(IntegrationEventWrapper<>)
            ? messageType.GetGenericArguments()[0]
            : messageType;

        if (ownerType.Assembly == typeof(FlightRoot).Assembly
            || ownerType == typeof(FlightCreated)
            || ownerType == typeof(FlightUpdated)
            || ownerType == typeof(FlightDeleted)
            || ownerType == typeof(AircraftCreated)
            || ownerType == typeof(AirportCreated)
            || ownerType == typeof(SeatCreated)
            || ownerType == typeof(SeatReserved))
            return services.GetRequiredService<IEventDelivery<FlightRoot>>();

        if (ownerType.Assembly == typeof(IdentityRoot).Assembly || ownerType == typeof(UserCreated))
            return services.GetRequiredService<IEventDelivery<IdentityRoot>>();

        if (ownerType.Assembly == typeof(PassengerRoot).Assembly
            || ownerType == typeof(PassengerCreated)
            || ownerType == typeof(PassengerRegistrationCompleted))
            return services.GetRequiredService<IEventDelivery<PassengerRoot>>();

        if (ownerType.Assembly == typeof(BookingRoot).Assembly || ownerType == typeof(BookingCreated))
            return services.GetRequiredService<IEventDelivery<BookingRoot>>();

        throw new InvalidOperationException($"No module owns message type '{messageType}'.");
    }
}

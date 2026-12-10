using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.Core.Event;
using MassTransit;
using Xunit;

namespace Unit.Test;

public class IntegrationEventContractTests
{
    [Theory]
    [InlineData(typeof(AircraftCreated), "AircraftCreated")]
    [InlineData(typeof(AirportCreated), "AirportCreated")]
    [InlineData(typeof(BookingCreated), "BookingCreated")]
    [InlineData(typeof(FlightCreated), "FlightCreated")]
    [InlineData(typeof(FlightDeleted), "FlightDeleted")]
    [InlineData(typeof(FlightUpdated), "FlightUpdated")]
    [InlineData(typeof(PassengerCreated), "PassengerCreated")]
    [InlineData(typeof(PassengerRegistrationCompleted), "PassengerRegistrationCompleted")]
    [InlineData(typeof(SeatCreated), "SeatCreated")]
    [InlineData(typeof(SeatReserved), "SeatReserved")]
    [InlineData(typeof(UserCreated), "UserCreated")]
    public void published_contract_keeps_its_wire_and_outbox_names(Type contract, string name)
    {
        Assert.Equal("Booking.Contracts.Messages", contract.Assembly.GetName().Name);
        Assert.True(typeof(IIntegrationEvent).IsAssignableFrom(contract));
        Assert.Equal(
            $"urn:message:BuildingBlocks.Contracts.EventBus.Messages:{name}",
            MessageUrn.ForTypeString(contract)
        );
        Assert.Equal($"BuildingBlocks.Contracts.EventBus.Messages.{name}", contract.FullName);
    }
}

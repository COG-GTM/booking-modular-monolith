using Flight.Data.Seed;
using Flight.Flights.Features;
using Flight.Flights.Models;
using Flight.Seats.Features;
using Flight.Seats.Models;
using Mapster;
using Xunit;

namespace Unit.Test.Persistence;

public class FlightSeedReadModelMappingTests
{
    [Fact]
    public void Seeded_flights_and_seats_expose_their_number_values()
    {
        var config = new TypeAdapterConfig();
        new FlightMappings().Register(config);
        new SeatMappings().Register(config);

        var seat = InitialData.Seats[0];
        var flight = InitialData.Flights[0];

        Assert.Equal(seat.SeatNumber.Value, seat.Adapt<SeatReadModel>(config).SeatNumber);
        Assert.Equal(flight.FlightNumber.Value, flight.Adapt<FlightReadModel>(config).FlightNumber);
    }
}

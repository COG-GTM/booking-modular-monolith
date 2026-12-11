using MongoDB.Bson.Serialization.Attributes;

namespace Booking.Booking.ValueObjects;

using Exceptions;

public record Trip
{
    [BsonElement]
    public string FlightNumber { get; }

    [BsonElement]
    public Guid AircraftId { get; }

    [BsonElement]
    public Guid DepartureAirportId { get; }

    [BsonElement]
    public Guid ArriveAirportId { get; }

    [BsonElement]
    public DateTime FlightDate { get; }

    [BsonElement]
    public decimal Price { get; }

    [BsonElement]
    public string Description { get; }

    [BsonElement]
    public string SeatNumber { get; }

    [BsonConstructor]
    private Trip(
        string flightNumber,
        Guid aircraftId,
        Guid departureAirportId,
        Guid arriveAirportId,
        DateTime flightDate,
        decimal price,
        string description,
        string seatNumber
    )
    {
        FlightNumber = flightNumber;
        AircraftId = aircraftId;
        DepartureAirportId = departureAirportId;
        ArriveAirportId = arriveAirportId;
        FlightDate = flightDate;
        Price = price;
        Description = description;
        SeatNumber = seatNumber;
    }

    public static Trip Of(
        string flightNumber,
        Guid aircraftId,
        Guid departureAirportId,
        Guid arriveAirportId,
        DateTime flightDate,
        decimal price,
        string description,
        string seatNumber
    )
    {
        if (string.IsNullOrWhiteSpace(flightNumber))
        {
            throw new InvalidFlightNumberException(flightNumber);
        }

        if (aircraftId == Guid.Empty)
        {
            throw new InvalidAircraftIdException(aircraftId);
        }

        if (departureAirportId == Guid.Empty)
        {
            throw new InvalidDepartureAirportIdException(departureAirportId);
        }

        if (arriveAirportId == Guid.Empty)
        {
            throw new InvalidArriveAirportIdException(departureAirportId);
        }

        if (flightDate == default)
        {
            throw new InvalidFlightDateException(flightDate);
        }

        if (price < 0)
        {
            throw new InvalidPriceException(price);
        }

        if (string.IsNullOrWhiteSpace(seatNumber))
        {
            throw new SeatNumberException(seatNumber);
        }

        return new Trip(
            flightNumber,
            aircraftId,
            departureAirportId,
            arriveAirportId,
            flightDate,
            price,
            description,
            seatNumber
        );
    }
}

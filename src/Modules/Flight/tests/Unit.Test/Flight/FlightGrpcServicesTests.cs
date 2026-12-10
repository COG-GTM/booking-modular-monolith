using System;
using System.Threading.Tasks;
using Flight.Flights.Dtos;
using Flight.Flights.Enums;
using Flight.Flights.Features.GettingFlightById.V1;
using Flight.GrpcServer.Services;
using Grpc.Core;
using MediatR;
using NSubstitute;
using Xunit;

namespace Unit.Test.Flight;

public class FlightGrpcServicesTests
{
    [Fact]
    public async Task GetById_returns_the_flight_dates_as_timestamps()
    {
        var flightDate = new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc);
        var departure = flightDate.AddHours(10);
        var arrival = departure.AddHours(2);
        var id = Guid.NewGuid();
        var flight = new FlightDto(
            id,
            "FL1",
            Guid.NewGuid(),
            Guid.NewGuid(),
            departure,
            arrival,
            Guid.NewGuid(),
            120,
            flightDate,
            FlightStatus.Completed,
            100
        );
        var mediator = Substitute.For<IMediator>();
        mediator
            .Send(new GetFlightById(id))
            .Returns(new global::Flight.Flights.Features.GettingFlightById.V1.GetFlightByIdResult(flight));

        var response = await new FlightGrpcServices(mediator).GetById(
            new global::Flight.GetByIdRequest { Id = id.ToString() },
            Substitute.For<ServerCallContext>()
        );

        Assert.Equal(flightDate, response.FlightDto.FlightDate.ToDateTime());
        Assert.Equal(departure, response.FlightDto.DepartureDate.ToDateTime());
        Assert.Equal(arrival, response.FlightDto.ArriveDate.ToDateTime());
    }
}

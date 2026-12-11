using System.Threading.Tasks;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Mapster;
using MediatR;

namespace Flight.GrpcServer.Services;

using System;
using Flights.Features.GettingFlightById.V1;
using Seats.Features.GettingAvailableSeats.V1;
using Seats.Features.ReservingSeat.V1;
using GetAvailableSeatsResult = GetAvailableSeatsResult;
using GetFlightByIdResult = GetFlightByIdResult;
using ReserveSeatResult = ReserveSeatResult;

public class FlightGrpcServices : FlightGrpcService.FlightGrpcServiceBase
{
    private readonly IMediator _mediator;

    public FlightGrpcServices(IMediator mediator)
    {
        _mediator = mediator;
    }

    public override async Task<GetFlightByIdResult> GetById(GetByIdRequest request, ServerCallContext context)
    {
        var result = await _mediator.Send(new GetFlightById(new Guid(request.Id)), context.CancellationToken);
        var response = result.Adapt<GetFlightByIdResult>();
        response.FlightDto.DepartureDate = Timestamp.FromDateTime(result.FlightDto.DepartureDate.ToUniversalTime());
        response.FlightDto.ArriveDate = Timestamp.FromDateTime(result.FlightDto.ArriveDate.ToUniversalTime());
        response.FlightDto.FlightDate = Timestamp.FromDateTime(result.FlightDto.FlightDate.ToUniversalTime());
        return response;
    }

    public override async Task<GetAvailableSeatsResult> GetAvailableSeats(
        GetAvailableSeatsRequest request,
        ServerCallContext context
    )
    {
        var result = new GetAvailableSeatsResult();

        var availableSeats = await _mediator.Send(
            new GetAvailableSeats(new Guid(request.FlightId)),
            context.CancellationToken
        );

        if (availableSeats?.SeatDtos == null)
        {
            return result;
        }

        foreach (var availableSeat in availableSeats.SeatDtos)
        {
            result.SeatDtos.Add(availableSeat.Adapt<SeatDtoResponse>());
        }

        return result;
    }

    public override async Task<ReserveSeatResult> ReserveSeat(ReserveSeatRequest request, ServerCallContext context)
    {
        var result = await _mediator.Send(
            new ReserveSeat(new Guid(request.FlightId), request.SeatNumber),
            context.CancellationToken
        );
        return result.Adapt<ReserveSeatResult>();
    }
}

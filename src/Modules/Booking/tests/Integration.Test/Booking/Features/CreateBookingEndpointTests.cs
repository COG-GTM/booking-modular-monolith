using System.Net;
using System.Net.Http.Json;
using Booking.Booking.Features.CreatingBook.V1;
using BuildingBlocks.Constants;
using BuildingBlocks.Web;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Integration.Test.Booking.Features;

public class CreateBookingEndpointTests
{
    [Fact]
    public async Task Booking_request_is_sent_to_mediator_without_a_mapper_and_returns_the_stream_revision()
    {
        const ulong streamRevision = 7;
        var request = new CreateBookingRequestDto(Guid.NewGuid(), Guid.NewGuid(), "Window seat");
        var mediator = Substitute.For<IMediator>();
        mediator
            .Send(Arg.Any<CreateBooking>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new CreateBookingResult(streamRevision)));

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddCustomVersioning();
        builder.Services.AddSingleton(mediator);
        builder.Services.AddAuthorization(options =>
            options.AddPolicy(IdentityConstant.ApiScopePolicy, policy => policy.RequireAssertion(_ => true))
        );

        await using var app = builder.Build();
        new CreateBookingEndpoint().MapEndpoint(app);
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.PostAsJsonAsync("/api/v1/booking", request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            new CreateBookingResponseDto(streamRevision),
            await response.Content.ReadFromJsonAsync<CreateBookingResponseDto>()
        );
        await mediator
            .Received(1)
            .Send(
                Arg.Is<CreateBooking>(command =>
                    command.PassengerId == request.PassengerId
                    && command.FlightId == request.FlightId
                    && command.Description == request.Description
                    && command.Id != Guid.Empty
                ),
                Arg.Any<CancellationToken>()
            );
    }
}

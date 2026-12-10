using System.Text.Json;
using Booking.Booking.Features.CreatingBook.V1;
using BuildingBlocks.OpenApi;
using BuildingBlocks.Web;
using MapsterMapper;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Integration.Test.Booking.Features;

public class CreateBookingOpenApiTests
{
    [Fact]
    public async Task OpenApi_declares_gateway_timeout_as_problem_details()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddAspnetOpenApi();
        builder.Services.AddCustomVersioning();
        builder.Services.AddSingleton(Substitute.For<IMediator>());
        builder.Services.AddSingleton(Substitute.For<IMapper>());

        await using var app = builder.Build();
        new CreateBookingEndpoint().MapEndpoint(app);
        app.MapOpenApi();
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var responses = document.RootElement.GetProperty("paths").GetProperty("/api/v1/booking")
            .GetProperty("post").GetProperty("responses");

        Assert.True(responses.GetProperty("504").GetProperty("content").TryGetProperty("application/problem+json", out _));
    }
}

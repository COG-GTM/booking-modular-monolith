using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Api.Extensions;
using BuildingBlocks.Core;
using BuildingBlocks.Core.Event;
using BuildingBlocks.OpenTelemetryCollector;
using BuildingBlocks.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Integration.Test.Booking.Features;

public class SharedInfrastructureTests
{
    [Theory]
    [InlineData(true, HttpStatusCode.Conflict)]
    [InlineData(false, HttpStatusCode.InternalServerError)]
    public async Task HostMapsConcurrencyFailuresToConflictAndOtherFailuresToInternalServerError(
        bool concurrencyFailure,
        HttpStatusCode expected
    )
    {
        var builder = CreateBuilder();
        builder.Services.AddProblemDetails();
        await using var app = builder.Build();
        app.UserSharedInfrastructure();
        app.MapGet(
            "/failure",
            () =>
                Task.FromException(
                    concurrencyFailure ? new DbUpdateConcurrencyException() : new InvalidOperationException()
                )
        );
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/failure");

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal((int)expected, problem?.Status);
    }

    [Fact]
    public async Task HttpDispatchAddsRequestCorrelationAndUserToTheDeliveredEvent()
    {
        var builder = CreateBuilder();
        var delivery = Substitute.For<IEventDelivery>();
        builder.Services.AddSingleton(delivery);
        builder.Services.AddHttpEventDispatching();
        await using var app = builder.Build();
        app.UserSharedInfrastructure();
        var correlationId = Guid.NewGuid();
        var userId = Guid.NewGuid().ToString();
        const string userName = "test-user";
        app.MapPost(
            "/dispatch",
            async (HttpContext context, IEventDispatcher dispatcher) =>
            {
                context.User = new ClaimsPrincipal(
                    new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, userId), new Claim(ClaimTypes.Name, userName)],
                        "test"
                    )
                );
                await dispatcher.SendAsync(new TestEvent(), cancellationToken: context.RequestAborted);
                return Results.NoContent();
            }
        );
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/dispatch");
        request.Headers.Add("correlationId", correlationId.ToString());

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await delivery
            .Received(1)
            .PublishAsync(
                Arg.Is<MessageEnvelope>(envelope =>
                    envelope.Message is TestEvent
                    && Equals(envelope.Headers["CorrelationId"], correlationId)
                    && Equals(envelope.Headers["UserId"], userId)
                    && Equals(envelope.Headers["UserName"], userName)
                ),
                Arg.Any<CancellationToken>()
            );
    }

    private static WebApplicationBuilder CreateBuilder()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseTestServer();
        builder.Configuration["HealthOptions:Enabled"] = "false";
        builder.Services.Configure<ObservabilityOptions>(options => options.UsePrometheusExporter = false);
        return builder;
    }

    private sealed record TestEvent : IIntegrationEvent;
}

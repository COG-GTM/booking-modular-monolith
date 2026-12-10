using BuildingBlocks.Exception;
using BuildingBlocks.Jwt;
using BuildingBlocks.MassTransit;
using BuildingBlocks.ProblemDetails;
using BuildingBlocks.Web;
using Flight;
using Flight.Extensions.Infrastructure;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;

namespace Flight.Host;

public sealed class Program
{
    public static Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.AddServiceDefaults();
        builder.Services.AddJwt();
        builder.Services.AddHttpEventDispatching();
        builder.Services.AddScoped<ICurrentUserProvider, CurrentUserProvider>();
        builder.Services.AddCustomVersioning();
        builder.Services.AddProblemDetails();
        builder.Services.AddEasyCaching(options => options.UseInMemory(builder.Configuration, "mem"));
        builder.Services.AddGrpc(options => options.Interceptors.Add<GrpcExceptionInterceptor>());
        builder.Services.AddCustomMassTransit(
            builder.Environment,
            builder.Configuration,
            typeof(ConsumeFilter<>),
            MessagingModule.For<FlightRoot>(nameof(Flight))
        );
        builder.AddFlightModules();

        var app = builder.Build();

        app.UseServiceDefaults();
        app.UseCustomProblemDetails(error =>
            error is DbUpdateConcurrencyException ? StatusCodes.Status409Conflict : null
        );
        app.UseCorrelationId();
        app.UseAuthentication();
        app.UseAuthorization();

        app.UseFlightModules();
        app.MapMinimalEndpoints();
        app.MapGrpcHealthChecksService();
        app.MapHealthChecks(
            "/health/live",
            new HealthCheckOptions { Predicate = check => check.Tags.Contains("live") }
        );
        app.MapHealthChecks(
            "/health/ready",
            new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") || check.Name == "rabbitmq" }
        );

        return app.RunAsync();
    }
}

using Booking;
using Booking.Extensions.Infrastructure;
using BuildingBlocks.Jwt;
using BuildingBlocks.MassTransit;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.ProblemDetails;
using BuildingBlocks.Web;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace Booking.Host;

public class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        builder.AddServiceDefaults();
        builder.Services.AddJwt();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUserProvider, CurrentUserProvider>();
        builder.Services.AddProblemDetails();
        builder.Services.AddCustomVersioning();
        builder.Services.AddHttpEventDispatching();
        builder.Services.AddEasyCaching(options => options.UseInMemory(builder.Configuration, "mem"));
        builder.Services.AddCustomMassTransit(
            builder.Environment,
            builder.Configuration,
            typeof(ConsumeFilter<>),
            MessagingModule.For<BookingRoot>(nameof(Booking))
        );
        builder.AddPersistMessageProcessor<BookingRoot>(nameof(Booking));
        builder.AddBookingModules();
        builder.Services.AddBookingHostReadiness();

        var app = builder.Build();

        app.UseServiceDefaults();
        app.UseCustomProblemDetails();
        app.UseCorrelationId();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseBookingModules(includeHostReadiness: true);
        app.MapMinimalEndpoints();

        if (!app.Environment.IsDevelopment())
        {
            app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = check => check.Tags.Contains("live") });
        }

        app.Run();
    }
}

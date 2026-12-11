using Api.Extensions;
using Booking;
using Booking.Extensions.Infrastructure;
using BuildingBlocks.Core;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.Web;
using Flight.Extensions.Infrastructure;
using Identity.Extensions.Infrastructure;
using Passenger.Extensions.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.AddSharedInfrastructure();

var flightEnabled = builder.Configuration.IsModuleEnabled("Flight");
var identityEnabled = builder.Configuration.IsModuleEnabled("Identity");
var passengerEnabled = builder.Configuration.IsModuleEnabled("Passenger");
var bookingEnabled = builder.Configuration.IsModuleEnabled("Booking");

if (flightEnabled)
    builder.AddFlightModules();
if (identityEnabled)
    builder.AddIdentityModules();
if (passengerEnabled)
    builder.AddPassengerModules();
if (bookingEnabled)
{
    builder.AddPersistMessageProcessor<BookingRoot>(nameof(Booking));
    builder.AddBookingModules();
}
builder.Services.AddScoped<IEventDelivery, MonolithEventDelivery>();
builder.Services.AddHttpEventDispatching();

var app = builder.Build();

// ref: https://learn.microsoft.com/en-us/aspnet/core/fundamentals/routing?view=aspnetcore-7.0#routing-basics
app.UseAuthentication();
app.UseAuthorization();

if (flightEnabled)
    app.UseFlightModules();
if (identityEnabled)
    app.UseIdentityModules();
if (passengerEnabled)
    app.UsePassengerModules();
if (bookingEnabled)
    app.UseBookingModules(includeHostReadiness: true);
app.MapGrpcHealthChecksService();

app.UserSharedInfrastructure(mapReadiness: !bookingEnabled);
app.MapMinimalEndpoints();

app.Run();

namespace Api
{
    public partial class Program { }
}

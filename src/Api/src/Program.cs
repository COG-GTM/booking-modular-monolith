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

builder.AddFlightModules();
builder.AddIdentityModules();
builder.AddPassengerModules();
builder.AddPersistMessageProcessor<BookingRoot>(nameof(Booking));
builder.AddBookingModules();
builder.Services.AddScoped<IEventDelivery>(sp => sp.GetRequiredService<IEventDelivery<BookingRoot>>());
builder.Services.AddHttpEventDispatching();

var app = builder.Build();

// ref: https://learn.microsoft.com/en-us/aspnet/core/fundamentals/routing?view=aspnetcore-7.0#routing-basics
app.UseAuthentication();
app.UseAuthorization();

app.UseFlightModules();
app.UseIdentityModules();
app.UsePassengerModules();
app.UsePersistMessageMigration<BookingRoot>(ensureDatabaseCreated: true);
app.UseBookingModules();
app.MapGrpcHealthChecksService();

app.UserSharedInfrastructure();
app.MapMinimalEndpoints();

app.Run();

namespace Api
{
    public partial class Program { }
}

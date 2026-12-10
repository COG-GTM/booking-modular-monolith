using global::Booking;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.TestBase;
using global::Booking.Extensions.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using Xunit;

namespace Integration.Test.Booking.Features;

public class BookingOutboxStartupTests
{
    [Fact]
    public async Task Booking_module_initializes_an_opted_in_sql_outbox()
    {
        await using var postgres = new PostgreSqlBuilder()
            .WithImage(TestContainers.PostgresContainerConfiguration.ImageName)
            .Build();
        await postgres.StartAsync();

        var builder = WebApplication.CreateBuilder();
        builder.Configuration["ConnectionStrings:booking-persist-message"] = postgres.GetConnectionString();
        builder.Services.AddHealthChecks();
        builder.AddPersistMessageProcessor<BookingRoot>("Booking");

        await using var app = builder.Build();
        app.UseBookingModules();

        await using var scope = app.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<PersistMessageDbContext<BookingRoot>>();
        Assert.Equal(0, await outbox.PersistMessage.CountAsync());
    }

    [Fact]
    public async Task Booking_module_can_start_without_a_sql_outbox()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddHealthChecks();

        await using var app = builder.Build();
        app.UseBookingModules();
    }
}

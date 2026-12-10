using BuildingBlocks.Web;
using MassTransit;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Xunit;
using BookingProgram = Booking.Host.Program;
using BookingRoot = Booking.BookingRoot;

namespace Integration.Test.Booking.Features;

public class BookingHostMessagingTests
{
    [Fact]
    public async Task Standalone_host_uses_the_configured_in_memory_transport_instead_of_RabbitMQ()
    {
        await using var host = new WebApplicationFactory<BookingProgram>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(Environments.Production);
            builder.UseSetting("MassTransitOptions:Transport", "InMemory");
            builder.ConfigureAppConfiguration(
                (_, configuration) =>
                    configuration.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["ConnectionStrings:rabbitmq"] = "amqp://localhost",
                            ["Modules:Booking:BackgroundProcessingEnabled"] = "false",
                            ["PersistMessageOptions:Enabled"] = "false",
                        }
                    )
            );
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IModuleOutboxMigration<BookingRoot>>();
                services.RemoveMassTransitHostedService();
            });
        });

        Assert.Equal("loopback", host.Services.GetRequiredService<IBus>().Address.Scheme);
    }
}

using Booking;
using Booking.Data;
using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.Core.Event;
using BuildingBlocks.EFCore;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.TestBase;
using Flight;
using Flight.Data;
using FluentAssertions;
using Identity;
using Identity.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Passenger;
using Passenger.Data;
using Xunit;

namespace Integration.Test.DataIsolation;

public class DataOwnershipIsolationTests : FlightIntegrationTestBase
{
    public DataOwnershipIsolationTests(TestFixture<Program, FlightDbContext, FlightReadDbContext> integrationTestFixture)
        : base(integrationTestFixture)
    {
    }

    [Fact]
    public void each_module_should_connect_to_its_own_isolated_postgres_database_and_credentials()
    {
        using var scope = Fixture.ServiceProvider.CreateScope();
        var sp = scope.ServiceProvider;

        var flightConn = new NpgsqlConnectionStringBuilder(
            sp.GetRequiredService<FlightDbContext>().Database.GetConnectionString()
        );
        var identityConn = new NpgsqlConnectionStringBuilder(
            sp.GetRequiredService<IdentityContext>().Database.GetConnectionString()
        );
        var passengerConn = new NpgsqlConnectionStringBuilder(
            sp.GetRequiredService<PassengerDbContext>().Database.GetConnectionString()
        );

        var databases = new[] { flightConn.Database, identityConn.Database, passengerConn.Database };
        databases.Distinct(StringComparer.OrdinalIgnoreCase).Should().HaveCount(3);

        var users = new[] { flightConn.Username, identityConn.Username, passengerConn.Username };
        users.Distinct(StringComparer.OrdinalIgnoreCase).Should().HaveCount(3);
    }

    [Fact]
    public async Task service_credentials_should_be_denied_access_to_other_services_databases()
    {
        var flightToIdentity = new NpgsqlConnectionStringBuilder(Fixture.FlightPostgresConnectionString)
        {
            Database = "identity_test",
        };

        await using var conn = new NpgsqlConnection(flightToIdentity.ConnectionString);
        var act = async () => await conn.OpenAsync();

        var ex = await act.Should().ThrowAsync<PostgresException>();
        ex.Which.SqlState.Should().Be("42501");
    }

    [Fact]
    public async Task outbox_and_inbox_stores_should_be_isolated_per_module_with_no_shared_persist_message_db()
    {
        using var scope = Fixture.ServiceProvider.CreateScope();
        var sp = scope.ServiceProvider;

        var flightOutbox = sp.GetRequiredService<PersistMessageDbContext<FlightRoot>>();
        var identityOutbox = sp.GetRequiredService<PersistMessageDbContext<IdentityRoot>>();
        var passengerOutbox = sp.GetRequiredService<PersistMessageDbContext<PassengerRoot>>();
        var bookingOutbox = sp.GetRequiredService<PersistMessageDbContext<BookingRoot>>();

        var outboxDatabases = new[]
        {
            new NpgsqlConnectionStringBuilder(flightOutbox.Database.GetConnectionString()).Database,
            new NpgsqlConnectionStringBuilder(identityOutbox.Database.GetConnectionString()).Database,
            new NpgsqlConnectionStringBuilder(passengerOutbox.Database.GetConnectionString()).Database,
            new NpgsqlConnectionStringBuilder(bookingOutbox.Database.GetConnectionString()).Database,
        };

        outboxDatabases.Distinct(StringComparer.OrdinalIgnoreCase).Should().HaveCount(4);
        outboxDatabases.Should().NotContain("persist_message");

        var flightProcessor = sp.GetRequiredService<IPersistMessageProcessor<FlightRoot>>();
        var markerId = Guid.CreateVersion7();
        var markerEvent = new AircraftCreated(markerId);
        await flightProcessor.PublishMessageAsync(new MessageEnvelope(markerEvent));
        var inboxId = await flightProcessor.AddReceivedMessageAsync(new MessageEnvelope(markerEvent));

        var flightOutboxCount = await flightOutbox.PersistMessage.CountAsync(x =>
            x.DeliveryType == MessageDeliveryType.Outbox && x.Data.Contains(markerId.ToString())
        );
        var flightInboxCount = await flightOutbox.PersistMessage.CountAsync(x => x.Id == inboxId);
        var identityCount = await identityOutbox.PersistMessage.CountAsync(x =>
            x.Id == inboxId || x.Data.Contains(markerId.ToString())
        );
        var passengerCount = await passengerOutbox.PersistMessage.CountAsync(x =>
            x.Id == inboxId || x.Data.Contains(markerId.ToString())
        );
        var bookingCount = await bookingOutbox.PersistMessage.CountAsync(x =>
            x.Id == inboxId || x.Data.Contains(markerId.ToString())
        );

        flightOutboxCount.Should().Be(1);
        flightInboxCount.Should().Be(1);
        identityCount.Should().Be(0);
        passengerCount.Should().Be(0);
        bookingCount.Should().Be(0);
    }

    [Fact]
    public void each_module_should_use_its_own_partitioned_mongo_read_database()
    {
        using var scope = Fixture.ServiceProvider.CreateScope();
        var sp = scope.ServiceProvider;

        var flightMongo = sp.GetRequiredService<FlightReadDbContext>().Database.DatabaseNamespace.DatabaseName;
        var passengerMongo = sp.GetRequiredService<PassengerReadDbContext>().Database.DatabaseNamespace.DatabaseName;
        var bookingMongo = sp.GetRequiredService<BookingReadDbContext>().Database.DatabaseNamespace.DatabaseName;

        var mongoDatabases = new[] { flightMongo, passengerMongo, bookingMongo };
        mongoDatabases.Distinct(StringComparer.OrdinalIgnoreCase).Should().HaveCount(3);
        flightMongo.Should().StartWith("flight_read");
        passengerMongo.Should().StartWith("passenger_read");
        bookingMongo.Should().StartWith("booking_read");
    }

    [Fact]
    public void data_seeders_should_be_scoped_per_service_db_context()
    {
        using var scope = Fixture.ServiceProvider.CreateScope();
        var sp = scope.ServiceProvider;

        var flightSeeders = sp.GetServices<IDataSeeder<FlightDbContext>>().ToList();
        var identitySeeders = sp.GetServices<IDataSeeder<IdentityContext>>().ToList();

        flightSeeders.Should().NotBeEmpty();
        identitySeeders.Should().NotBeEmpty();
        flightSeeders.Select(s => s.GetType()).Should().NotIntersectWith(identitySeeders.Select(s => s.GetType()));
    }
}

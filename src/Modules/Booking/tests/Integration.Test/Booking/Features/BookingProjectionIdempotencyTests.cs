using Api;
using Booking;
using Booking.Booking.Features.CreatingBook.V1;
using Booking.Booking.ValueObjects;
using Booking.Data;
using BuildingBlocks.EventStoreDB.Events;
using BuildingBlocks.TestBase;
using FluentAssertions;
using MongoDB.Driver;
using MongoDB.Driver.Linq;
using Xunit;
using BookingAggregate = Booking.Booking.Models.Booking;

namespace Integration.Test.Booking.Features;

public class BookingProjectionIdempotencyTests : BookingIntegrationTestBase
{
    public BookingProjectionIdempotencyTests(TestReadFixture<Program, BookingReadDbContext> integrationTestFixture)
        : base(integrationTestFixture) { }

    [Fact]
    public async Task replaying_booking_created_event_does_not_insert_duplicate_read_models()
    {
        var bookingId = Guid.NewGuid();
        var booking = BookingAggregate.Create(
            bookingId,
            PassengerInfo.Of("Replay Passenger"),
            Trip.Of(
                "AB505",
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                new DateTime(2035, 6, 1, 10, 0, 0, DateTimeKind.Utc),
                250m,
                "Idempotent replay test",
                "12A"
            )
        );
        var domainEvent = Assert.IsType<BookingCreatedDomainEvent>(Assert.Single(booking.DomainEvents));

        var streamEvent = new StreamEvent<BookingCreatedDomainEvent>(domainEvent, new EventMetadata(0, 1));

        await Fixture.ExecuteReadContextAsync(async db =>
        {
            var projection = new BookingProjection(db);
            await projection.ProcessEventAsync(streamEvent);
            await projection.ProcessEventAsync(streamEvent);

            var matching = await db.Booking.AsQueryable().Where(x => x.BookId == bookingId).ToListAsync();
            matching.Should().ContainSingle();
            matching[0].BookId.Should().Be(bookingId);
            matching[0].Trip.FlightNumber.Should().Be("AB505");
        });
    }
}

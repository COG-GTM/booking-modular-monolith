using Booking.Booking.Features.CreatingBook.V1;
using Booking.Booking.ValueObjects;
using BuildingBlocks.EventStoreDB.Serialization;
using Xunit;
using BookingAggregate = Booking.Booking.Models.Booking;

namespace Integration.Test.Booking.Features;

public class BookingCreatedDomainEventTests
{
    [Fact]
    public void Booking_created_preserves_the_aggregate_id_and_details_when_replayed()
    {
        var bookingId = Guid.NewGuid();
        var passenger = PassengerInfo.Of("Test Passenger");
        var trip = Trip.Of(
            "AB123",
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            new DateTime(2035, 1, 18, 14, 30, 0, DateTimeKind.Utc),
            123.45m,
            "Return trip",
            "33F"
        );

        var booking = BookingAggregate.Create(bookingId, passenger, trip);
        var created = Assert.IsType<BookingCreatedDomainEvent>(Assert.Single(booking.DomainEvents));

        Assert.Equal(bookingId, booking.Id);
        Assert.Equal(bookingId, created.Id);

        var persistedEvent = created.ToJson().FromJson<BookingCreatedDomainEvent>();
        var replayed = new BookingAggregate();
        replayed.When(persistedEvent);

        Assert.Equal(bookingId, replayed.Id);
        Assert.Equal(passenger, replayed.PassengerInfo);
        Assert.Equal(trip, replayed.Trip);
    }
}

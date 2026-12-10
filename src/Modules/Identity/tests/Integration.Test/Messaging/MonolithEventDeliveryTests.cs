using System;
using System.Threading;
using System.Threading.Tasks;
using Api.Extensions;
using Booking;
using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.Core;
using BuildingBlocks.Core.Event;
using Flight;
using Flight.Aircrafts.Features.CreatingAircraft.V1;
using Identity;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Passenger;
using Passenger.Identity.Consumers.RegisteringNewUser.V1;
using Passenger.Passengers.Features.CompletingRegisterPassenger.V1;
using Xunit;
using PassengerType = Passenger.Passengers.Enums.PassengerType;

namespace Integration.Test.Messaging;

public class MonolithEventDeliveryTests
{
    [Fact]
    public Task should_publish_user_created_to_identity() =>
        AssertPublishesToAsync<IdentityRoot>(new UserCreated(Guid.NewGuid(), "Test User", "A12345678"));

    [Fact]
    public Task should_publish_passenger_contracts_to_passenger() =>
        AssertPublishesToAsync<PassengerRoot>(
            new PassengerCreated(Guid.NewGuid()),
            new PassengerRegistrationCompleted(Guid.NewGuid())
        );

    [Fact]
    public Task should_publish_booking_created_to_booking() =>
        AssertPublishesToAsync<BookingRoot>(new BookingCreated(Guid.NewGuid()));

    [Fact]
    public Task should_publish_flight_contracts_to_flight() =>
        AssertPublishesToAsync<FlightRoot>(
            new FlightCreated(Guid.NewGuid()),
            new FlightUpdated(Guid.NewGuid()),
            new FlightDeleted(Guid.NewGuid()),
            new AircraftCreated(Guid.NewGuid()),
            new AirportCreated(Guid.NewGuid()),
            new SeatCreated(Guid.NewGuid()),
            new SeatReserved(Guid.NewGuid())
        );

    [Fact]
    public Task should_resolve_a_wrapped_event_by_its_domain_events_assembly() =>
        AssertPublishesToAsync<PassengerRoot>(
            new IntegrationEventWrapper<PassengerCreatedDomainEvent>(
                new PassengerCreatedDomainEvent(Guid.NewGuid(), "Test Passenger", "A12345678")
            )
        );

    [Fact]
    public Task should_schedule_flight_internal_commands_in_flight() =>
        AssertSchedulesInAsync<FlightRoot>(
            new CreateAircraftMongo(Guid.NewGuid(), "Test Aircraft", "Test Model", 2020)
        );

    [Fact]
    public Task should_schedule_passenger_internal_commands_in_passenger() =>
        AssertSchedulesInAsync<PassengerRoot>(
            new CompleteRegisterPassengerMongoCommand(
                Guid.NewGuid(),
                "A12345678",
                "Test Passenger",
                PassengerType.Female,
                30
            )
        );

    [Fact]
    public async Task should_reject_an_event_with_no_owning_module()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var message = new MessageEnvelope(new UnownedEvent());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => CreateDelivery(services).PublishAsync(message, CancellationToken.None)
        );

        Assert.Contains(typeof(UnownedEvent).FullName!, exception.Message, StringComparison.Ordinal);
    }

    private static async Task AssertPublishesToAsync<TModule>(params IIntegrationEvent[] messages)
    {
        var moduleDelivery = Substitute.For<IEventDelivery<TModule>>();
        using var services = new ServiceCollection().AddSingleton(moduleDelivery).BuildServiceProvider();
        using var cancellation = new CancellationTokenSource();
        var delivery = CreateDelivery(services);

        foreach (var message in messages)
        {
            var envelope = new MessageEnvelope(message);

            await delivery.PublishAsync(envelope, cancellation.Token);

            await moduleDelivery.Received(1).PublishAsync(envelope, cancellation.Token);
        }
    }

    private static async Task AssertSchedulesInAsync<TModule>(IInternalCommand command)
    {
        var moduleDelivery = Substitute.For<IEventDelivery<TModule>>();
        using var services = new ServiceCollection().AddSingleton(moduleDelivery).BuildServiceProvider();
        using var cancellation = new CancellationTokenSource();

        await CreateDelivery(services).ScheduleAsync(command, cancellation.Token);

        await moduleDelivery.Received(1).ScheduleAsync(command, cancellation.Token);
    }

    private static IEventDelivery CreateDelivery(IServiceProvider services) =>
        (IEventDelivery)
            ActivatorUtilities.CreateInstance(
                services,
                typeof(SharedInfrastructureExtensions).Assembly.GetType(
                    "Api.Extensions.MonolithEventDelivery",
                    throwOnError: true
                )!
            );

    private sealed record UnownedEvent : IIntegrationEvent;
}

using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.Core;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.TestBase;
using Flight;
using Flight.Data;
using FluentAssertions;
using Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Integration.Test.DataIsolation;

public class EventDispatcherStoreOwnershipTests : FlightIntegrationTestBase
{
    public EventDispatcherStoreOwnershipTests(
        TestFixture<Program, FlightDbContext, FlightReadDbContext> integrationTestFixture
    )
        : base(integrationTestFixture) { }

    [Fact]
    public async Task typed_dispatchers_should_write_integration_events_only_to_their_own_outboxes()
    {
        await using var scope = Fixture.ServiceProvider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var aircraftId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();

        await services.GetRequiredService<IEventDispatcher<FlightRoot>>().SendAsync(new AircraftCreated(aircraftId));
        await services
            .GetRequiredService<IEventDispatcher<IdentityRoot>>()
            .SendAsync(new UserCreated(userId, "Test User", "TEST"));

        var flightMessages = await GetMatchingOutboxRows<FlightRoot>(services, aircraftId, userId);
        var identityMessages = await GetMatchingOutboxRows<IdentityRoot>(services, aircraftId, userId);

        flightMessages.Should().ContainSingle().Which.DataType.Should().Be(typeof(AircraftCreated).FullName);
        identityMessages.Should().ContainSingle().Which.DataType.Should().Be(typeof(UserCreated).FullName);
    }

    private static Task<List<PersistMessage>> GetMatchingOutboxRows<TModule>(
        IServiceProvider services,
        Guid aircraftId,
        Guid userId
    )
    {
        var aircraftMarker = aircraftId.ToString();
        var userMarker = userId.ToString();

        return services
            .GetRequiredService<PersistMessageDbContext<TModule>>()
            .PersistMessage.AsNoTracking()
            .Where(message =>
                message.DeliveryType == MessageDeliveryType.Outbox
                && (message.Data.Contains(aircraftMarker) || message.Data.Contains(userMarker))
            )
            .ToListAsync();
    }
}

using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.Core;
using BuildingBlocks.Core.Event;
using BuildingBlocks.PersistMessageProcessor;
using Flight.Aircrafts.Features.CreatingAircraft.V1;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Xunit;

namespace Flight.Unit.Test.Common;

public class ModuleEventDeliveryTests
{
    [Fact]
    public async Task FlightDispatcherPublishesAndSchedulesThroughTheFlightProcessor()
    {
        var appBuilder = WebApplication.CreateBuilder();
        appBuilder.AddPersistMessageProcessor<FlightRoot>(nameof(Flight));
        appBuilder.Services.AddModuleEventDispatcher<FlightRoot, FlightEventMapper>();

        var processor = Substitute.For<IPersistMessageProcessor<FlightRoot>>();
        appBuilder.Services.Replace(ServiceDescriptor.Singleton(processor));

        await using var app = appBuilder.Build();
        await using var scope = app.Services.CreateAsyncScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IEventDispatcher<FlightRoot>>();
        var aircraft = new AircraftCreatedDomainEvent(Guid.NewGuid(), "Test Aircraft", "Test Model", 2025, false);
        using var cancellation = new CancellationTokenSource();

        await dispatcher.SendAsync(aircraft, typeof(CreateAircraftMongo), cancellation.Token);

        await processor
            .Received(1)
            .PublishMessageAsync(
                Arg.Is<MessageEnvelope>(envelope => Equals(envelope.Message, new AircraftCreated(aircraft.Id))),
                cancellation.Token
            );
        await processor
            .Received(1)
            .AddInternalMessageAsync<IInternalCommand>(
                new CreateAircraftMongo(aircraft.Id, aircraft.Name, aircraft.Model, aircraft.ManufacturingYear),
                cancellation.Token
            );
    }
}

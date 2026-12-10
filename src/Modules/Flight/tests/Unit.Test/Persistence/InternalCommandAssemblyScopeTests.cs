using BuildingBlocks.PersistMessageProcessor;
using Flight;
using Flight.Flights.Features.DeletingFlight.V1;
using FluentAssertions;
using MassTransit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Unit.Test.Persistence;

public class InternalCommandAssemblyScopeTests
{
    [Fact]
    public async Task ProcessAsync_should_dispatch_internal_commands_from_the_module_assembly()
    {
        await using var store = CreateStore<FlightRoot>();
        var mediator = Substitute.For<IMediator>();
        var processor = CreateProcessor(store, mediator);
        var command = new DeleteFlight(Guid.NewGuid());
        await processor.AddInternalMessageAsync(command);
        var message = await store.PersistMessage.SingleAsync();

        await processor.ProcessAsync(message.Id, MessageDeliveryType.Internal);

        await mediator.Received(1).Send(Arg.Is<object>(value => command.Equals(value)), CancellationToken.None);
        message.MessageStatus.Should().Be(MessageStatus.Processed);
    }

    [Fact]
    public async Task ProcessAsync_should_not_dispatch_internal_commands_from_another_assembly()
    {
        await using var store = CreateStore<OtherModuleRoot>();
        var mediator = Substitute.For<IMediator>();
        var processor = CreateProcessor(store, mediator);
        await processor.AddInternalMessageAsync(new DeleteFlight(Guid.NewGuid()));
        var message = await store.PersistMessage.SingleAsync();

        await processor.ProcessAsync(message.Id, MessageDeliveryType.Internal);

        await mediator.DidNotReceive().Send(Arg.Any<object>(), Arg.Any<CancellationToken>());
        message.MessageStatus.Should().Be(MessageStatus.InProgress);
    }

    private static PersistMessageDbContext<TModule> CreateStore<TModule>() =>
        new(
            new DbContextOptionsBuilder<PersistMessageDbContext<TModule>>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options
        );

    private static PersistMessageProcessor<TModule> CreateProcessor<TModule>(
        PersistMessageDbContext<TModule> store,
        IMediator mediator
    ) =>
        new(NullLogger<PersistMessageProcessor<TModule>>.Instance, mediator, store, Substitute.For<IPublishEndpoint>());

    private sealed class OtherModuleRoot;
}

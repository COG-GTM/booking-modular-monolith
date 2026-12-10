using BuildingBlocks.Core.Event;

namespace BuildingBlocks.Core;

public interface IEventDelivery
{
    Task PublishAsync(MessageEnvelope message, CancellationToken cancellationToken);

    Task ScheduleAsync(IInternalCommand command, CancellationToken cancellationToken);
}

public interface IEventDelivery<TModule> : IEventDelivery { }

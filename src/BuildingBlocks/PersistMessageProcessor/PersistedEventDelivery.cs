using BuildingBlocks.Core;
using BuildingBlocks.Core.Event;

namespace BuildingBlocks.PersistMessageProcessor;

internal class PersistedEventDelivery(IPersistMessageProcessor processor) : IEventDelivery
{
    public Task PublishAsync(MessageEnvelope message, CancellationToken cancellationToken)
        => processor.PublishMessageAsync(message, cancellationToken);

    public Task ScheduleAsync(IInternalCommand command, CancellationToken cancellationToken)
        => processor.AddInternalMessageAsync(command, cancellationToken);
}

internal sealed class PersistedEventDelivery<TModule>(IPersistMessageProcessor<TModule> processor)
    : PersistedEventDelivery(processor), IEventDelivery<TModule> { }

using BuildingBlocks.Core;
using BuildingBlocks.Core.Event;

namespace BuildingBlocks.PersistMessageProcessor;

internal sealed class PersistedEventDelivery(IPersistMessageProcessor processor) : IEventDelivery
{
    public Task PublishAsync(MessageEnvelope message, CancellationToken cancellationToken)
        => processor.PublishMessageAsync(message, cancellationToken);

    public Task ScheduleAsync(IInternalCommand command, CancellationToken cancellationToken)
        => processor.AddInternalMessageAsync(command, cancellationToken);
}

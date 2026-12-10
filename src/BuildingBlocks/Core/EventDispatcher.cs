using BuildingBlocks.Core.Event;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Core;

public class EventDispatcher(
    IEnumerable<IEventMapper> eventMappers,
    ILogger<EventDispatcher> logger,
    IEventDelivery? eventDelivery = null,
    IEventHeaders? eventHeaders = null
)
    : IEventDispatcher
{
    private readonly CompositeEventMapper _eventMapper = new(eventMappers);

    private IEventDelivery Delivery => eventDelivery
        ?? throw new InvalidOperationException("Register an IEventDelivery to dispatch integration events or internal commands.");

    public async Task SendAsync<T>(IReadOnlyList<T> events, Type type = null,
                                   CancellationToken cancellationToken = default)
        where T : IEvent
    {
        if (events.Count > 0)
        {
            var eventType =
                type != null && type.IsAssignableTo(typeof(IInternalCommand))
                    ? EventType.InternalCommand
                    : EventType.DomainEvent;

            async Task PublishIntegrationEvent(IReadOnlyList<IIntegrationEvent> integrationEvents)
            {
                foreach (var integrationEvent in integrationEvents)
                {
                    await Delivery.PublishAsync(
                        new MessageEnvelope(integrationEvent, eventHeaders?.GetHeaders()),
                        cancellationToken);
                }
            }

            switch (events)
            {
                case IReadOnlyList<IDomainEvent> domainEvents:
                {
                    var integrationEvents = await MapDomainEventToIntegrationEventAsync(domainEvents)
                        .ConfigureAwait(false);

                    await PublishIntegrationEvent(integrationEvents);
                    break;
                }

                case IReadOnlyList<IIntegrationEvent> integrationEvents:
                    await PublishIntegrationEvent(integrationEvents);
                    break;
            }

            if (eventType == EventType.InternalCommand && events is IReadOnlyList<IDomainEvent> internalDomainEvents)
            {
                var internalMessages = await MapDomainEventToInternalCommandAsync(internalDomainEvents)
                    .ConfigureAwait(false);

                foreach (var internalMessage in internalMessages)
                {
                    await Delivery.ScheduleAsync(internalMessage, cancellationToken);
                }
            }
        }
    }

    public async Task SendAsync<T>(T @event, Type type = null, CancellationToken cancellationToken = default)
        where T : IEvent => await SendAsync(new[] { @event }, type, cancellationToken);

    private Task<IReadOnlyList<IIntegrationEvent>> MapDomainEventToIntegrationEventAsync(
        IReadOnlyList<IDomainEvent> events
    )
    {
        logger.LogTrace("Processing integration events start...");

        var wrappedIntegrationEvents = GetWrappedIntegrationEvents(events.ToList())?.ToList();
        if (wrappedIntegrationEvents?.Count > 0)
            return Task.FromResult<IReadOnlyList<IIntegrationEvent>>(wrappedIntegrationEvents);

        var integrationEvents = new List<IIntegrationEvent>();
        foreach (var @event in events)
        {
            var eventType = @event.GetType();
            logger.LogTrace($"Handling domain event: {eventType.Name}");

            var integrationEvent = _eventMapper.MapToIntegrationEvent(@event);

            if (integrationEvent is null)
                continue;

            integrationEvents.Add(integrationEvent);
        }

        logger.LogTrace("Processing integration events done...");

        return Task.FromResult<IReadOnlyList<IIntegrationEvent>>(integrationEvents);
    }

    private Task<IReadOnlyList<IInternalCommand>> MapDomainEventToInternalCommandAsync(
        IReadOnlyList<IDomainEvent> events
    )
    {
        logger.LogTrace("Processing internal message start...");

        var internalCommands = new List<IInternalCommand>();
        foreach (var @event in events)
        {
            var eventType = @event.GetType();
            logger.LogTrace($"Handling domain event: {eventType.Name}");

            var integrationEvent = _eventMapper.MapToInternalCommand(@event);

            if (integrationEvent is null)
                continue;

            internalCommands.Add(integrationEvent);
        }

        logger.LogTrace("Processing internal message done...");

        return Task.FromResult<IReadOnlyList<IInternalCommand>>(internalCommands);
    }

    private IEnumerable<IIntegrationEvent> GetWrappedIntegrationEvents(IReadOnlyList<IDomainEvent> domainEvents)
    {
        foreach (var domainEvent in domainEvents.Where(x => x is IHaveIntegrationEvent))
        {
            var genericType = typeof(IntegrationEventWrapper<>).MakeGenericType(domainEvent.GetType());

            var domainNotificationEvent = (IIntegrationEvent)Activator.CreateInstance(genericType, domainEvent);

            yield return domainNotificationEvent;
        }
    }

}

internal sealed class EventDispatcher<TModule>(
    IEnumerable<IEventMapper> eventMappers,
    ILogger<EventDispatcher<TModule>> logger,
    IEventDelivery<TModule>? eventDelivery,
    IEventHeaders? eventHeaders
) : EventDispatcher(eventMappers, logger, eventDelivery, eventHeaders), IEventDispatcher<TModule> { }

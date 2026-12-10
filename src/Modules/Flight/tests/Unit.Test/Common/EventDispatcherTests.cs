using BuildingBlocks.Core;
using BuildingBlocks.Core.Event;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Flight.Unit.Test.Common;

public class EventDispatcherTests
{
    [Fact]
    public async Task DispatchesWithOnlyTheRegisteredModuleMapper()
    {
        var delivery = new RecordingDelivery();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddModuleEventDispatcher<ModuleMapper, ModuleMapper>();
        services.AddEventDispatching();
        services.AddScoped<IEventMapper, ModuleMapper>();
        services.AddSingleton<IEventDelivery>(delivery);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IEventDispatcher>();

        await dispatcher.SendAsync<IDomainEvent>(
            [new UnmappedEvent(), new DomainEvent(12)],
            typeof(FollowUpCommand));

        var envelope = Assert.Single(delivery.Published);
        Assert.Equal(new IntegrationEvent(12), envelope.Message);
        Assert.Empty(envelope.Headers);
        Assert.Equal(new FollowUpCommand(12), Assert.Single(delivery.Scheduled));
    }

    [Fact]
    public async Task RequiresDeliveryOnlyWhenThereIsAnEventToSend()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddEventDispatching();

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IEventDispatcher>();

        await dispatcher.SendAsync(new UnmappedEvent());
        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.SendAsync(new IntegrationEvent(12)));
    }

    private sealed record DomainEvent(int Id) : IDomainEvent;

    private sealed record UnmappedEvent : IDomainEvent;

    private sealed record IntegrationEvent(int Id) : IIntegrationEvent;

    private sealed record FollowUpCommand(int Id) : IInternalCommand;

    private sealed class ModuleMapper : IEventMapper
    {
        public IIntegrationEvent? MapToIntegrationEvent(IDomainEvent @event)
            => @event is DomainEvent mapped ? new IntegrationEvent(mapped.Id) : null;

        public IInternalCommand? MapToInternalCommand(IDomainEvent @event)
            => @event is DomainEvent mapped ? new FollowUpCommand(mapped.Id) : null;
    }

    private sealed class RecordingDelivery : IEventDelivery
    {
        public List<MessageEnvelope> Published { get; } = [];

        public List<IInternalCommand> Scheduled { get; } = [];

        public Task PublishAsync(MessageEnvelope message, CancellationToken cancellationToken)
        {
            Published.Add(message);
            return Task.CompletedTask;
        }

        public Task ScheduleAsync(IInternalCommand command, CancellationToken cancellationToken)
        {
            Scheduled.Add(command);
            return Task.CompletedTask;
        }
    }
}

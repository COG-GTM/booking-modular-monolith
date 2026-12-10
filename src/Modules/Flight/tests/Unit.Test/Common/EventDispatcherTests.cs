using BuildingBlocks.Core;
using BuildingBlocks.Core.Event;
using BuildingBlocks.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
    public async Task ModuleOnlyHostDispatchesUntypedEventsThroughItsModule()
    {
        var delivery = new RecordingDelivery();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddModuleEventDispatcher<ModuleMapper, ModuleMapper>();
        services.AddSingleton<IEventDelivery<ModuleMapper>>(delivery);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IEventDispatcher>();

        await dispatcher.SendAsync(new DomainEvent(12), typeof(FollowUpCommand));
        await dispatcher.SendAsync(new IntegrationEvent(42));

        Assert.Equal(new[] { new IntegrationEvent(12), new IntegrationEvent(42) }, delivery.Published.Select(e => e.Message));
        Assert.Equal(new FollowUpCommand(12), Assert.Single(delivery.Scheduled));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModuleFirstHostUsesModuleMappersAndExplicitUntypedDelivery(bool useHttp)
    {
        var moduleDelivery = new RecordingDelivery();
        var untypedDelivery = new RecordingDelivery();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddModuleEventDispatcher<ModuleMapper, ModuleMapper>();
        services.AddSingleton<IEventDelivery<ModuleMapper>>(moduleDelivery);
        if (useHttp)
            services.AddHttpEventDispatching();
        else
            services.AddEventDispatching();
        services.TryAddSingleton<IEventDelivery>(untypedDelivery);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var dispatcher = scope.ServiceProvider.GetRequiredService<IEventDispatcher>();

        await dispatcher.SendAsync(new DomainEvent(12));
        await dispatcher.SendAsync(new IntegrationEvent(42));

        Assert.Equal(new[] { new IntegrationEvent(12), new IntegrationEvent(42) }, untypedDelivery.Published.Select(e => e.Message));
        Assert.Empty(moduleDelivery.Published);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DispatcherUsesOneModuleDeliveryForBothModuleMappers(bool typed)
    {
        var delivery = new RecordingDelivery();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddModuleEventDispatcher<ModuleMapper, ModuleMapper>();
        services.AddModuleEventDispatcher<ModuleMapper, SecondModuleMapper>();
        services.AddSingleton<IEventDelivery<ModuleMapper>>(delivery);

        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        var dispatcher = typed
            ? scope.ServiceProvider.GetRequiredService<IEventDispatcher<ModuleMapper>>()
            : scope.ServiceProvider.GetRequiredService<IEventDispatcher>();

        await dispatcher.SendAsync<IDomainEvent>([new DomainEvent(12), new SecondDomainEvent(24)], typeof(FollowUpCommand));
        await dispatcher.SendAsync(new IntegrationEvent(42));

        Assert.Equal(
            new[] { new IntegrationEvent(12), new IntegrationEvent(24), new IntegrationEvent(42) },
            delivery.Published.Select(e => e.Message)
        );
        Assert.Equal(new[] { new FollowUpCommand(12), new FollowUpCommand(24) }, delivery.Scheduled);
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

    private sealed record SecondDomainEvent(int Id) : IDomainEvent;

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

    private sealed class SecondModuleMapper : IEventMapper
    {
        public IIntegrationEvent? MapToIntegrationEvent(IDomainEvent @event)
            => @event is SecondDomainEvent mapped ? new IntegrationEvent(mapped.Id) : null;

        public IInternalCommand? MapToInternalCommand(IDomainEvent @event)
            => @event is SecondDomainEvent mapped ? new FollowUpCommand(mapped.Id) : null;
    }

    private sealed class RecordingDelivery : IEventDelivery<ModuleMapper>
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

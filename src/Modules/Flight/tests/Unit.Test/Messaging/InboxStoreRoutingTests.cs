using System.Linq.Expressions;
using BuildingBlocks.Core.Event;
using BuildingBlocks.MassTransit;
using BuildingBlocks.PersistMessageProcessor;
using FluentAssertions;
using MassTransit;
using MassTransit.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;
using static Unit.Test.Messaging.MessagingConfigurationTests;

namespace Unit.Test.Messaging;

public class InboxStoreRoutingTests
{
    [Fact]
    public async Task should_process_the_inbox_in_the_store_for_the_registered_receive_endpoint()
    {
        var configuration = new ConfigurationBuilder().Build();
        var environment = Substitute.For<IWebHostEnvironment>();
        environment.EnvironmentName.Returns("test");
        var moduleProcessor = CreateProcessor<IPersistMessageProcessor<DemoEventConsumer>>();
        var fallbackProcessor = CreateProcessor<IPersistMessageProcessor>();
        var inboxProcessed = new TaskCompletionSource<IPersistMessageProcessor>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        foreach (var processor in new IPersistMessageProcessor[] { moduleProcessor, fallbackProcessor })
        {
            processor
                .ProcessInboxAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
                .Returns(_ =>
                {
                    inboxProcessed.TrySetResult(processor);
                    return Task.CompletedTask;
                });
        }

        var services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConfiguration>(configuration)
            .AddScoped(_ => moduleProcessor)
            .AddScoped(_ => fallbackProcessor);
        services.AddCustomMassTransit(
            environment,
            configuration,
            TransportType.InMemory,
            typeof(ConsumeFilter<>),
            MessagingModule.For<DemoEventConsumer>("BookingService")
        );
        await using var provider = services.BuildServiceProvider();
        var harness = provider.GetTestHarness();
        await harness.Start();

        var messageId = NewId.NextGuid();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await harness.Bus.Publish(new DemoEvent(), x => x.MessageId = messageId, timeout.Token);

        var processorUsed = await inboxProcessed.Task.WaitAsync(timeout.Token);
        processorUsed.Should().BeSameAs(moduleProcessor);
        var inboxId = InboxMessageId.Create(messageId, new Uri("loopback://localhost/booking-service-demo-event"));
        await moduleProcessor
            .Received(1)
            .AddReceivedMessageAsync(Arg.Any<MessageEnvelope>(), inboxId, Arg.Any<CancellationToken>());
        fallbackProcessor.ReceivedCalls().Should().BeEmpty();
    }

    [Theory]
    [InlineData("disabled-service-demo-event")]
    [InlineData("legacy-service-demo-event")]
    [InlineData("unmapped-endpoint")]
    public async Task should_use_the_fallback_store_when_the_endpoint_has_no_module_store(string endpoint)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?> { ["Modules:DisabledService:BackgroundProcessingEnabled"] = "false" }
            )
            .Build();
        var stores = new InboxStores(
            [
                MessagingModule.For<DemoEventConsumer>("EnabledService"),
                MessagingModule.For<DemoEventConsumer>("DisabledService"),
                new MessagingModule("LegacyService", typeof(DemoEventConsumer).Assembly),
            ],
            configuration
        );
        var moduleProcessor = CreateProcessor<IPersistMessageProcessor<DemoEventConsumer>>();
        var fallbackProcessor = CreateProcessor<IPersistMessageProcessor>();
        await using var provider = new ServiceCollection()
            .AddSingleton(stores)
            .AddSingleton(moduleProcessor)
            .AddSingleton(fallbackProcessor)
            .BuildServiceProvider();
        var filter = new ConsumeFilter<DemoEvent>(provider, NullLogger<ConsumeFilter<DemoEvent>>.Instance);
        var context = Substitute.For<ConsumeContext<DemoEvent>>();
        var receiveContext = Substitute.For<ReceiveContext>();
        var address = new Uri($"rabbitmq://broker/tenant/{endpoint}");
        receiveContext.InputAddress.Returns(address);
        context.ReceiveContext.Returns(receiveContext);
        var messageId = NewId.NextGuid();
        context.MessageId.Returns(messageId);
        context.Message.Returns(new DemoEvent());
        var headers = Substitute.For<Headers>();
        headers.GetEnumerator().Returns(_ => Enumerable.Empty<HeaderValue>().GetEnumerator());
        context.Headers.Returns(headers);
        var next = Substitute.For<IPipe<ConsumeContext<DemoEvent>>>();

        await filter.Send(context, next);

        await next.Received(1).Send(context);
        await fallbackProcessor.Received(1).ProcessInboxAsync(InboxMessageId.Create(messageId, address));
        moduleProcessor.ReceivedCalls().Should().BeEmpty();
    }

    private static TProcessor CreateProcessor<TProcessor>()
        where TProcessor : class, IPersistMessageProcessor
    {
        var processor = Substitute.For<TProcessor>();
        processor
            .GetByFilterAsync(Arg.Any<Expression<Func<PersistMessage, bool>>>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<PersistMessage>());
        return processor;
    }
}

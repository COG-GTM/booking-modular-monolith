using BuildingBlocks.Core.Event;
using BuildingBlocks.MassTransit;
using BuildingBlocks.PersistMessageProcessor;
using FluentAssertions;
using MassTransit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Unit.Test.Messaging;

public class InboxFilterTests
{
    [Fact]
    public async Task should_retry_a_pending_delivery_without_inserting_a_second_row_and_deduplicate_per_queue()
    {
        await using var store = new PersistMessageDbContext(
            new DbContextOptionsBuilder<PersistMessageDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options
        );
        var processor = new PersistMessageProcessor(
            NullLogger<PersistMessageProcessor>.Instance,
            Substitute.For<IMediator>(),
            store,
            Substitute.For<IPublishEndpoint>()
        );
        var filter = new ConsumeFilter<InboxEvent>(processor, NullLogger<ConsumeFilter<InboxEvent>>.Instance);
        var message = new InboxEvent(Guid.NewGuid());
        var brokerId = Guid.NewGuid();
        var firstDelivery = Delivery(message, brokerId, "rabbitmq://first-broker/tenant/passenger-event");
        var redelivery = Delivery(message, brokerId, "rabbitmq://second-broker/tenant/passenger-event");
        var anotherQueue = Delivery(message, brokerId, "rabbitmq://first-broker/tenant/booking-event");
        var failingHandler = Substitute.For<IPipe<ConsumeContext<InboxEvent>>>();
        failingHandler
            .Send(firstDelivery)
            .Returns(Task.FromException(new InvalidOperationException("Transient failure")));
        var handler = Substitute.For<IPipe<ConsumeContext<InboxEvent>>>();

        Func<Task> firstAttempt = () => filter.Send(firstDelivery, failingHandler);
        await firstAttempt.Should().ThrowAsync<InvalidOperationException>();

        var pending = await store.PersistMessage.SingleAsync();
        pending.Id.Should().NotBe(message.EventId).And.NotBe(brokerId);
        pending.DeliveryType.Should().Be(MessageDeliveryType.Inbox);
        pending.MessageStatus.Should().Be(MessageStatus.InProgress);

        await filter.Send(redelivery, handler);
        await filter.Send(redelivery, handler);
        await filter.Send(anotherQueue, handler);

        await handler.Received(1).Send(redelivery);
        await handler.Received(1).Send(anotherQueue);
        var inbox = await store.PersistMessage.ToListAsync();
        inbox.Should().HaveCount(2).And.Contain(pending);
        inbox
            .Should()
            .OnlyContain(row =>
                row.DeliveryType == MessageDeliveryType.Inbox && row.MessageStatus == MessageStatus.Processed
            );
    }

    [Fact]
    public async Task should_deliver_a_message_without_a_broker_id_without_writing_an_inbox_row()
    {
        var processor = Substitute.For<IPersistMessageProcessor>();
        var filter = new ConsumeFilter<InboxEvent>(processor, NullLogger<ConsumeFilter<InboxEvent>>.Instance);
        var delivery = Delivery(new InboxEvent(Guid.NewGuid()), null, "rabbitmq://broker/tenant/passenger-event");
        var handler = Substitute.For<IPipe<ConsumeContext<InboxEvent>>>();

        await filter.Send(delivery, handler);

        await handler.Received(1).Send(delivery);
        processor.ReceivedCalls().Should().BeEmpty();
    }

    private static ConsumeContext<InboxEvent> Delivery(InboxEvent message, Guid? brokerId, string address)
    {
        var delivery = Substitute.For<ConsumeContext<InboxEvent>>();
        var receiveContext = Substitute.For<ReceiveContext>();
        receiveContext.InputAddress.Returns(new Uri(address));
        delivery.ReceiveContext.Returns(receiveContext);
        delivery.MessageId.Returns(brokerId);
        delivery.Message.Returns(message);
        var headers = Substitute.For<Headers>();
        headers.GetEnumerator().Returns(_ => Enumerable.Empty<HeaderValue>().GetEnumerator());
        delivery.Headers.Returns(headers);
        return delivery;
    }

    public record InboxEvent(Guid EventId) : IEvent;
}

using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.Core.Event;
using BuildingBlocks.MassTransit;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.TestBase;
using FluentAssertions;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Passenger;
using Passenger.Data;
using Xunit;

namespace Integration.Test.Identity;

public class OutboxDeliveryTests : PassengerIntegrationTestBase
{
    public OutboxDeliveryTests(TestFixture<Program, PassengerDbContext, PassengerReadDbContext> integrationTestFactory)
        : base(integrationTestFactory) { }

    [Fact]
    public async Task should_deliver_the_outbox_row_id_and_serialized_headers_to_the_rabbitmq_consumer()
    {
        var message = new UserCreated(NewId.NextGuid(), "Sam", NewId.NextGuid().ToString("N")[^10..]);
        var observer = new OutboxDeliveryObserver(message.Id);
        using var handle = Fixture.ServiceProvider.GetRequiredService<IBus>().ConnectConsumeObserver(observer);
        Guid outboxId;
        await using (var scope = Fixture.ServiceProvider.CreateAsyncScope())
        {
            var processor = scope.ServiceProvider.GetRequiredService<IPersistMessageProcessor<PassengerRoot>>();
            await processor.PublishMessageAsync(
                new MessageEnvelope(
                    message,
                    new Dictionary<string, object?>
                    {
                        ["booking-label"] = "onboarding",
                        ["booking-count"] = 42,
                        ["booking-enabled"] = true,
                        ["booking-absent"] = null,
                    }
                )
            );
            var dbContext = scope.ServiceProvider.GetRequiredService<PersistMessageDbContext<PassengerRoot>>();
            outboxId = await dbContext
                .PersistMessage.Where(row =>
                    row.DeliveryType == MessageDeliveryType.Outbox && row.Data.Contains(message.Id.ToString())
                )
                .Select(row => row.Id)
                .SingleAsync();
        }

        var context = await observer.Delivery.Task.WaitAsync(TimeSpan.FromSeconds(30));
        context.ReceiveContext.InputAddress.Scheme.Should().Be("rabbitmq");
        context.MessageId.Should().Be(outboxId);
        context.Headers.Get<string>("booking-label").Should().Be("onboarding");
        context.Headers.Get<string>("booking-count").Should().Be("42");
        context.Headers.Get<string>("booking-enabled").Should().Be("true");
        context.Headers.TryGetHeader("booking-absent", out _).Should().BeFalse();

        var inboxId = InboxMessageId.Create(outboxId, context.ReceiveContext.InputAddress);
        await using var inboxScope = Fixture.ServiceProvider.CreateAsyncScope();
        var inbox = inboxScope.ServiceProvider.GetRequiredService<IPersistMessageProcessor<PassengerRoot>>();
        (await Fixture.WaitUntilConditionMet(async () => await inbox.ExistMessageAsync(inboxId) is not null))
            .Should()
            .BeTrue();
    }

    private sealed class OutboxDeliveryObserver(Guid userId) : IConsumeObserver
    {
        public TaskCompletionSource<ConsumeContext<UserCreated>> Delivery { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task PreConsume<T>(ConsumeContext<T> context)
            where T : class => Task.CompletedTask;

        public Task PostConsume<T>(ConsumeContext<T> context)
            where T : class
        {
            if (context is ConsumeContext<UserCreated> userCreated && userCreated.Message.Id == userId)
                Delivery.TrySetResult(userCreated);

            return Task.CompletedTask;
        }

        public Task ConsumeFault<T>(ConsumeContext<T> context, Exception exception)
            where T : class => Task.CompletedTask;
    }
}

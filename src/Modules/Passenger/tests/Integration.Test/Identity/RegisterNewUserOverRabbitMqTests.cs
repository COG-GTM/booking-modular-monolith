using System.Net;
using System.Text.Json;
using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.MassTransit;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.TestBase;
using EasyNetQ.Management.Client;
using EasyNetQ.Management.Client.Model;
using FluentAssertions;
using MassTransit;
using MassTransit.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Passenger;
using Passenger.Data;
using Passenger.Identity.Consumers.RegisteringNewUser.V1;
using Xunit;

namespace Integration.Test.Identity;

public class RegisterNewUserOverRabbitMqTests : PassengerIntegrationTestBase
{
    private const string VirtualHost = "/";
    private const string EndpointName = "passenger-register-new-user-handler";

    public RegisterNewUserOverRabbitMqTests(
        TestFixture<Program, PassengerDbContext, PassengerReadDbContext> integrationTestFactory
    )
        : base(integrationTestFactory) { }

    [Fact]
    public async Task should_bind_passenger_consumer_to_its_own_rabbitmq_queue()
    {
        // Arrange
        using var managementClient = Fixture.CreateRabbitMqManagementClient();
        var bus = Fixture.ServiceProvider.GetRequiredService<IBus>();

        // Act
        var queue = await managementClient.GetQueueAsync(VirtualHost, EndpointName);
        var bindings = await managementClient.GetBindingsWithSourceAsync(
            VirtualHost,
            MessageUrn.ForTypeString<UserCreated>()["urn:message:".Length..]
        );

        // Assert
        bus.Address.Scheme.Should().Be("rabbitmq");
        queue.Name.Should().Be(EndpointName);
        bindings.Should().Contain(x => x.Destination == EndpointName);
    }

    [Fact]
    public async Task should_create_passenger_from_user_created_and_skip_redelivery_via_inbox()
    {
        // Arrange
        var messageId = NewId.NextGuid();
        var passportNumber = NewPassportNumber();
        var userCreated = new UserCreated(NewId.NextGuid(), "Sam", passportNumber);
        var inboxId = InboxMessageId.Create(messageId, new Uri($"rabbitmq://localhost/{EndpointName}"));

        // Act
        await Fixture.Publish(userCreated, messageId);

        // Assert
        (await Fixture.WaitUntilConditionMet(() => PassengerExistsAsync(passportNumber)))
            .Should()
            .BeTrue();
        (await Fixture.WaitUntilConditionMet(() => InboxStatusIsAsync(inboxId, MessageStatus.Processed)))
            .Should()
            .BeTrue();

        // Arrange: remove the passenger so a second handler run would be visible.
        await Fixture.ExecuteDbContextAsync(db =>
            db.Passengers.Where(x => x.PassportNumber.Value == passportNumber).ExecuteDeleteAsync()
        );

        var receiveObserver = new MessageIdReceiveObserver(messageId);
        using var observerHandle = Fixture
            .ServiceProvider.GetRequiredService<IBus>()
            .ConnectReceiveObserver(receiveObserver);

        // Act: redeliver the same broker message.
        await Fixture.Publish(userCreated, messageId);

        // Assert
        (await Fixture.WaitUntilConditionMet(() => Task.FromResult(receiveObserver.Received)))
            .Should()
            .BeTrue();
        receiveObserver.Faulted.Should().BeFalse();
        (await PassengerExistsAsync(passportNumber)).Should().BeFalse();
        (await CountInboxRowsAsync(inboxId)).Should().Be(1);
    }

    [Fact]
    public async Task should_retry_failing_user_created_and_move_it_to_error_queue()
    {
        // Arrange
        var messageId = NewId.NextGuid();
        var invalidUser = new UserCreated(NewId.NextGuid(), string.Empty, NewPassportNumber());
        var inboxId = InboxMessageId.Create(messageId, new Uri($"rabbitmq://localhost/{EndpointName}"));
        using var managementClient = Fixture.CreateRabbitMqManagementClient();
        var harness = Fixture.ServiceProvider.GetTestHarness();

        // Act
        await Fixture.Publish(invalidUser, messageId);

        // Assert
        (
            await Fixture.WaitUntilConditionMet(
                () => harness.Published.Any<Fault<UserCreated>>(x => x.Context.Message.Message.Id == invalidUser.Id)
            )
        )
            .Should()
            .BeTrue();

        IReadOnlyList<Message> errorMessages = [];
        (
            await Fixture.WaitUntilConditionMet(async () =>
            {
                try
                {
                    errorMessages = await managementClient.GetMessagesFromQueueAsync(
                        VirtualHost,
                        $"{EndpointName}_error",
                        new GetMessagesFromQueueInfo(10, AckMode.AckRequeueTrue)
                    );
                }
                catch (UnexpectedHttpStatusCodeException e) when (e.StatusCode == HttpStatusCode.NotFound)
                {
                    return false;
                }

                return errorMessages.Any(x => HasMessageId(x, messageId));
            })
        ).Should().BeTrue();

        var headers = JsonSerializer.SerializeToElement(
            errorMessages.Single(x => HasMessageId(x, messageId)).Properties["headers"]
        );
        headers.GetProperty("MT-Fault-RetryCount").ToString().Should().Be("3");
        headers.GetProperty("MT-Fault-ConsumerType").ToString().Should().Contain(nameof(RegisterNewUserHandler));
        (await InboxStatusIsAsync(inboxId, MessageStatus.InProgress)).Should().BeTrue();
    }

    private static bool HasMessageId(Message message, Guid messageId) =>
        message.Properties.TryGetValue("message_id", out var value) && value?.ToString() == messageId.ToString();

    private static string NewPassportNumber() => NewId.NextGuid().ToString("N")[^10..];

    private Task<bool> PassengerExistsAsync(string passportNumber) =>
        Fixture.ExecuteDbContextAsync(db =>
            db.Passengers.AsNoTracking().AnyAsync(x => x.PassportNumber.Value == passportNumber)
        );

    private async Task<bool> InboxStatusIsAsync(Guid inboxId, MessageStatus status)
    {
        using var scope = Fixture.ServiceProvider.CreateScope();
        var persistMessageDbContext = scope.ServiceProvider.GetRequiredService<
            PersistMessageDbContext<PassengerRoot>
        >();

        return await persistMessageDbContext
            .PersistMessage.AsNoTracking()
            .AnyAsync(x => x.Id == inboxId && x.DeliveryType == MessageDeliveryType.Inbox && x.MessageStatus == status);
    }

    private async Task<int> CountInboxRowsAsync(Guid inboxId)
    {
        using var scope = Fixture.ServiceProvider.CreateScope();
        var persistMessageDbContext = scope.ServiceProvider.GetRequiredService<
            PersistMessageDbContext<PassengerRoot>
        >();

        return await persistMessageDbContext.PersistMessage.AsNoTracking().CountAsync(x => x.Id == inboxId);
    }

    private sealed class MessageIdReceiveObserver(Guid messageId) : IReceiveObserver
    {
        private volatile bool _received;
        private volatile bool _faulted;

        public bool Received => _received;

        public bool Faulted => _faulted;

        public Task PreReceive(ReceiveContext context) => Task.CompletedTask;

        public Task PostReceive(ReceiveContext context)
        {
            if (
                context.TryGetPayload<RabbitMqBasicConsumeContext>(out var rabbitMqContext)
                && rabbitMqContext.Properties.MessageId == messageId.ToString()
            )
            {
                _received = true;
            }

            return Task.CompletedTask;
        }

        public Task PostConsume<T>(ConsumeContext<T> context, TimeSpan duration, string consumerType)
            where T : class => Task.CompletedTask;

        public Task ConsumeFault<T>(
            ConsumeContext<T> context,
            TimeSpan duration,
            string consumerType,
            Exception exception
        )
            where T : class
        {
            if (context.MessageId == messageId)
                _faulted = true;

            return Task.CompletedTask;
        }

        public Task ReceiveFault(ReceiveContext context, Exception exception)
        {
            if (
                context.TryGetPayload<RabbitMqBasicConsumeContext>(out var rabbitMqContext)
                && rabbitMqContext.Properties.MessageId == messageId.ToString()
            )
            {
                _faulted = true;
            }

            return Task.CompletedTask;
        }
    }
}

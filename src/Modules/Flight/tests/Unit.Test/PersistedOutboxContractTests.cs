using System.Diagnostics;
using System.Text.Json;
using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.Core.Event;
using BuildingBlocks.PersistMessageProcessor;
using MassTransit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Unit.Test;

public class PersistedOutboxContractTests
{
    [Fact]
    public async Task should_restore_the_request_trace_when_an_outbox_message_is_published_later()
    {
        await using var dbContext = CreateDbContext();
        var publishEndpoint = Substitute.For<IPublishEndpoint>();
        var processor = CreateProcessor(dbContext, publishEndpoint);
        ActivityContext dispatch = default;
        ActivitySpanId dispatchParent = default;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Booking.Outbox",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.TraceStateString == "vendor=sample")
                {
                    dispatch = activity.Context;
                    dispatchParent = activity.ParentSpanId;
                }
            },
        };
        ActivitySource.AddActivityListener(listener);
        var notification = new LocalEvent(Guid.NewGuid());
        ActivityContext original;
        using (var request = new Activity("request").SetIdFormat(ActivityIdFormat.W3C).Start())
        {
            request.TraceStateString = "vendor=sample";
            original = request.Context;
            await processor.PublishMessageAsync(new MessageEnvelope(notification));
        }

        var outboxId = await dbContext.PersistMessage.Select(row => row.Id).SingleAsync();
        await processor.ProcessAsync(outboxId, MessageDeliveryType.Outbox);

        Assert.Equal(original.TraceId, dispatch.TraceId);
        Assert.Equal(original.SpanId, dispatchParent);
        Assert.NotEqual(original.SpanId, dispatch.SpanId);
        await publishEndpoint
            .Received(1)
            .Publish(
                Arg.Is<object>(message => notification.Equals(message)),
                Arg.Any<IPipe<PublishContext>>(),
                Arg.Any<CancellationToken>()
            );
    }

    [Fact]
    public async Task should_replay_an_outbox_row_written_before_the_contract_moved()
    {
        var messageId = Guid.NewGuid();
        var data = $$"""
            {
              "Message": {
                "Id": "{{messageId}}",
                "Name": "Ada Lovelace",
                "PassportNumber": "AB123456"
              },
              "Headers": {}
            }
            """;

        await AssertReplay(
            messageId,
            "BuildingBlocks.Contracts.EventBus.Messages.UserCreated",
            data,
            new UserCreated(messageId, "Ada Lovelace", "AB123456")
        );
    }

    [Fact]
    public async Task should_still_resolve_events_outside_the_contracts_package()
    {
        var messageId = Guid.NewGuid();
        var notification = new LocalEvent(messageId);
        var data = JsonSerializer.Serialize(new MessageEnvelope(notification));

        await AssertReplay(messageId, typeof(LocalEvent).FullName!, data, notification);
    }

    [Theory]
    [InlineData("BuildingBlocks.Contracts.EventBus.Messages.RemovedEvent")]
    [InlineData("")]
    public async Task should_leave_an_unresolved_outbox_row_unprocessed(string dataType)
    {
        await using var dbContext = CreateDbContext();
        var publishEndpoint = Substitute.For<IPublishEndpoint>();
        var processor = CreateProcessor(dbContext, publishEndpoint);
        var row = new PersistMessage(
            Guid.NewGuid(),
            dataType,
            """{"Message":{"Id":"unrecognized"},"Headers":{}}""",
            MessageDeliveryType.Outbox
        );
        dbContext.PersistMessage.Add(row);
        await dbContext.SaveChangesAsync();

        await processor.ProcessAsync(row.Id, MessageDeliveryType.Outbox);

        Assert.Empty(publishEndpoint.ReceivedCalls());
        dbContext.ChangeTracker.Clear();
        Assert.Equal(MessageStatus.InProgress, (await dbContext.PersistMessage.SingleAsync()).MessageStatus);
    }

    private static async Task AssertReplay(Guid messageId, string typeName, string data, IEvent expected)
    {
        await using var dbContext = CreateDbContext();
        var publishEndpoint = Substitute.For<IPublishEndpoint>();
        var processor = CreateProcessor(dbContext, publishEndpoint);
        dbContext.PersistMessage.Add(new PersistMessage(messageId, typeName, data, MessageDeliveryType.Outbox));
        await dbContext.SaveChangesAsync();

        await processor.ProcessAsync(messageId, MessageDeliveryType.Outbox);

        await publishEndpoint
            .Received(1)
            .Publish(
                Arg.Is<object>(message => expected.Equals(message)),
                Arg.Any<IPipe<PublishContext>>(),
                Arg.Any<CancellationToken>()
            );
        dbContext.ChangeTracker.Clear();
        Assert.Equal(MessageStatus.Processed, (await dbContext.PersistMessage.SingleAsync()).MessageStatus);
    }

    private static PersistMessageDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<PersistMessageDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new PersistMessageDbContext(options);
    }

    private static PersistMessageProcessor CreateProcessor(
        PersistMessageDbContext dbContext,
        IPublishEndpoint publishEndpoint
    )
    {
        return new PersistMessageProcessor(
            NullLogger<PersistMessageProcessor>.Instance,
            Substitute.For<IMediator>(),
            dbContext,
            publishEndpoint
        );
    }

    public record LocalEvent(Guid Id) : IEvent;
}

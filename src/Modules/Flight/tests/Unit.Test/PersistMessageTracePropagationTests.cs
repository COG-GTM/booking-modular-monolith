using System.Diagnostics;
using System.Text.Json;
using BuildingBlocks.Core.Event;
using BuildingBlocks.PersistMessageProcessor;
using MassTransit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Unit.Test;

public class PersistMessageTracePropagationTests
{
    [Fact]
    public async Task OutboxDispatchStripsStaleTraceHeadersWhenActivityStartsAndPreservesCustomHeaders()
    {
        await using var dbContext = CreateDbContext();
        var headers = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var publishEndpoint = CreateCapturingPublishEndpoint(headers);
        var processor = CreateProcessor(dbContext, publishEndpoint);

        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Booking.Outbox",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);

        var notification = new TraceTestEvent(Guid.NewGuid());
        var correlationId = Guid.NewGuid().ToString();
        using (var request = new Activity("request").SetIdFormat(ActivityIdFormat.W3C).Start())
        {
            request.TraceStateString = "vendor=outbox";
            var envelope = new MessageEnvelope(
                notification,
                new Dictionary<string, object?> { ["x-correlation-id"] = correlationId }
            );
            await processor.PublishMessageAsync(envelope);
        }

        var outboxId = await dbContext.PersistMessage.Select(row => row.Id).SingleAsync();
        await processor.ProcessAsync(outboxId, MessageDeliveryType.Outbox);

        Assert.Equal(correlationId, headers["x-correlation-id"]);
        Assert.False(headers.ContainsKey("traceparent"));
        Assert.False(headers.ContainsKey("tracestate"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-valid-traceparent")]
    public async Task OutboxDispatchPublishesCleanlyWhenTraceParentIsMissingOrMalformed(string? traceParent)
    {
        await using var dbContext = CreateDbContext();
        var headers = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var publishEndpoint = CreateCapturingPublishEndpoint(headers);
        var processor = CreateProcessor(dbContext, publishEndpoint);

        var messageId = Guid.NewGuid();
        var envelopeHeaders = new Dictionary<string, object?> { ["x-custom"] = "keep-me" };
        if (traceParent is not null)
            envelopeHeaders["traceparent"] = traceParent;

        var data = JsonSerializer.Serialize(new MessageEnvelope(new TraceTestEvent(messageId), envelopeHeaders));
        dbContext.PersistMessage.Add(
            new PersistMessage(messageId, typeof(TraceTestEvent).FullName!, data, MessageDeliveryType.Outbox)
        );
        await dbContext.SaveChangesAsync();

        await processor.ProcessAsync(messageId, MessageDeliveryType.Outbox);

        Assert.Equal("keep-me", headers["x-custom"]);
        dbContext.ChangeTracker.Clear();
        Assert.Equal(MessageStatus.Processed, (await dbContext.PersistMessage.SingleAsync()).MessageStatus);
    }

    [Fact]
    public async Task InboxMessagesDoNotCaptureCurrentActivityTraceHeaders()
    {
        await using var dbContext = CreateDbContext();
        var processor = CreateProcessor(dbContext, Substitute.For<IPublishEndpoint>());

        using (var request = new Activity("incoming").SetIdFormat(ActivityIdFormat.W3C).Start())
        {
            request.TraceStateString = "vendor=inbox";
            await processor.AddReceivedMessageAsync(new MessageEnvelope(new TraceTestEvent(Guid.NewGuid())));
        }

        var row = await dbContext.PersistMessage.SingleAsync();
        var persisted = JsonSerializer.Deserialize<MessageEnvelope>(row.Data);

        Assert.NotNull(persisted);
        Assert.False(persisted.Headers.ContainsKey("traceparent"));
        Assert.False(persisted.Headers.ContainsKey("tracestate"));
    }

    private static IPublishEndpoint CreateCapturingPublishEndpoint(IDictionary<string, object?> capturedHeaders)
    {
        var sendHeaders = Substitute.For<SendHeaders>();
        sendHeaders
            .When(h => h.Set(Arg.Any<string>(), Arg.Any<string>()))
            .Do(call => capturedHeaders[call.ArgAt<string>(0)] = call.ArgAt<string>(1));
        sendHeaders
            .When(h => h.Set(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<bool>()))
            .Do(call => capturedHeaders[call.ArgAt<string>(0)] = call.ArgAt<object?>(1));

        var publishContext = Substitute.For<PublishContext>();
        publishContext.Headers.Returns(sendHeaders);

        var publishEndpoint = Substitute.For<IPublishEndpoint>();
        publishEndpoint
            .Publish(Arg.Any<object>(), Arg.Any<IPipe<PublishContext>>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var pipe = call.ArgAt<IPipe<PublishContext>>(1);
                await pipe.Send(publishContext);
            });
        return publishEndpoint;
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

    public record TraceTestEvent(Guid Id) : IEvent;
}

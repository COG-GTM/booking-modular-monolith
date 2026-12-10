using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Core.Event;
using BuildingBlocks.PersistMessageProcessor;
using MassTransit;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.MassTransit;

// Inbox: records each (message, receive endpoint) pair in the persist-message store and skips redeliveries
// of a message the endpoint has already processed.
public class ConsumeFilter<T> : IFilter<ConsumeContext<T>>
    where T : class
{
    private readonly IPersistMessageProcessor _persistMessageProcessor;
    private readonly ILogger<ConsumeFilter<T>> _logger;

    public ConsumeFilter(IPersistMessageProcessor persistMessageProcessor, ILogger<ConsumeFilter<T>> logger)
    {
        _persistMessageProcessor = persistMessageProcessor;
        _logger = logger;
    }

    public async Task Send(ConsumeContext<T> context, IPipe<ConsumeContext<T>> next)
    {
        if (context.MessageId is not { } messageId)
        {
            _logger.LogWarning("Message {MessageType} has no MessageId; processing it without inbox deduplication.", typeof(T).Name);
            await next.Send(context);
            return;
        }

        var inboxId = InboxMessageId.Create(messageId, context.ReceiveContext.InputAddress);

        if (await _persistMessageProcessor.ExistMessageAsync(inboxId, context.CancellationToken) is not null)
        {
            _logger.LogInformation(
                "Message {MessageId} of type {MessageType} was already processed by {InputAddress}; skipping.",
                messageId,
                typeof(T).Name,
                context.ReceiveContext.InputAddress
            );
            return;
        }

        var pending = await _persistMessageProcessor.GetByFilterAsync(
            x => x.Id == inboxId && x.DeliveryType == MessageDeliveryType.Inbox,
            context.CancellationToken
        );

        if (pending.Count == 0)
        {
            await _persistMessageProcessor.AddReceivedMessageAsync(
                new MessageEnvelope(context.Message, context.Headers.ToDictionary(x => x.Key, x => x.Value)),
                inboxId,
                context.CancellationToken
            );
        }

        await next.Send(context);

        await _persistMessageProcessor.ProcessInboxAsync(inboxId, context.CancellationToken);
    }

    public void Probe(ProbeContext context)
    {
        context.CreateFilterScope("inbox");
    }
}

public static class InboxMessageId
{
    // Deterministic per (MessageId, receive endpoint): stable across redeliveries and distinct from the outbox row id.
    public static Guid Create(Guid messageId, Uri? inputAddress)
    {
        var endpointName = inputAddress?.Segments.LastOrDefault()?.Trim('/') ?? string.Empty;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{messageId:N}|{endpointName}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}

using System.Diagnostics;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using Ardalis.GuardClauses;
using BuildingBlocks.Core.Event;
using BuildingBlocks.Utils;
using MassTransit;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.PersistMessageProcessor;

using Microsoft.EntityFrameworkCore;

public class PersistMessageProcessor : IPersistMessageProcessor
{
    private const string TraceParentHeader = "traceparent";
    private const string TraceStateHeader = "tracestate";
    private static readonly ActivitySource OutboxActivitySource = new("Booking.Outbox");

    private readonly ILogger<PersistMessageProcessor> _logger;
    private readonly IMediator _mediator;
    private readonly IPersistMessageDbContext _persistMessageDbContext;
    private readonly IPublishEndpoint _publishEndpoint;

    public PersistMessageProcessor(
        ILogger<PersistMessageProcessor> logger,
        IMediator mediator,
        IPersistMessageDbContext persistMessageDbContext,
        IPublishEndpoint publishEndpoint
    )
    {
        _logger = logger;
        _mediator = mediator;
        _persistMessageDbContext = persistMessageDbContext;
        _publishEndpoint = publishEndpoint;
    }

    public async Task PublishMessageAsync<TMessageEnvelope>(
        TMessageEnvelope messageEnvelope,
        CancellationToken cancellationToken = default
    )
        where TMessageEnvelope : MessageEnvelope
    {
        await SavePersistMessageAsync(messageEnvelope, MessageDeliveryType.Outbox, cancellationToken);
    }

    public Task<Guid> AddReceivedMessageAsync<TMessageEnvelope>(
        TMessageEnvelope messageEnvelope,
        CancellationToken cancellationToken = default
    )
        where TMessageEnvelope : MessageEnvelope
    {
        return SavePersistMessageAsync(messageEnvelope, MessageDeliveryType.Inbox, cancellationToken);
    }

    public Task<Guid> AddReceivedMessageAsync<TMessageEnvelope>(
        TMessageEnvelope messageEnvelope,
        Guid messageId,
        CancellationToken cancellationToken = default
    )
        where TMessageEnvelope : MessageEnvelope
    {
        return SavePersistMessageAsync(messageEnvelope, MessageDeliveryType.Inbox, cancellationToken, messageId);
    }

    public async Task AddInternalMessageAsync<TCommand>(
        TCommand internalCommand,
        CancellationToken cancellationToken = default
    )
        where TCommand : class, IInternalCommand
    {
        await SavePersistMessageAsync(
            new MessageEnvelope(internalCommand),
            MessageDeliveryType.Internal,
            cancellationToken
        );
    }

    public async Task<IReadOnlyList<PersistMessage>> GetByFilterAsync(
        Expression<Func<PersistMessage, bool>> predicate,
        CancellationToken cancellationToken = default
    )
    {
        return (
            await _persistMessageDbContext.PersistMessage.Where(predicate).ToListAsync(cancellationToken)
        ).AsReadOnly();
    }

    public Task<PersistMessage> ExistMessageAsync(Guid messageId, CancellationToken cancellationToken = default)
    {
        return _persistMessageDbContext.PersistMessage.FirstOrDefaultAsync(
            x =>
                x.Id == messageId
                && x.DeliveryType == MessageDeliveryType.Inbox
                && x.MessageStatus == MessageStatus.Processed,
            cancellationToken
        );
    }

    public async Task ProcessAsync(
        Guid messageId,
        MessageDeliveryType deliveryType,
        CancellationToken cancellationToken = default
    )
    {
        var message = await _persistMessageDbContext.PersistMessage.FirstOrDefaultAsync(
            x => x.Id == messageId && x.DeliveryType == deliveryType,
            cancellationToken
        );

        if (message is null)
            return;

        switch (deliveryType)
        {
            case MessageDeliveryType.Internal:
                var sentInternalMessage = await ProcessInternalAsync(message, cancellationToken);
                if (sentInternalMessage)
                {
                    await ChangeMessageStatusAsync(message, cancellationToken);
                    break;
                }
                else
                {
                    return;
                }

            case MessageDeliveryType.Outbox:
                var sentOutbox = await ProcessOutboxAsync(message, cancellationToken);
                if (sentOutbox)
                {
                    await ChangeMessageStatusAsync(message, cancellationToken);
                    break;
                }
                else
                {
                    return;
                }
        }
    }

    public async Task ProcessAllAsync(CancellationToken cancellationToken = default)
    {
        var messages = await _persistMessageDbContext
            .PersistMessage.Where(x =>
                x.MessageStatus != MessageStatus.Processed && x.DeliveryType != MessageDeliveryType.Inbox
            )
            .ToListAsync(cancellationToken);

        foreach (var message in messages)
        {
            await ProcessAsync(message.Id, message.DeliveryType, cancellationToken);
        }
    }

    public async Task ProcessInboxAsync(Guid messageId, CancellationToken cancellationToken = default)
    {
        var message = await _persistMessageDbContext.PersistMessage.FirstOrDefaultAsync(
            x =>
                x.Id == messageId
                && x.DeliveryType == MessageDeliveryType.Inbox
                && x.MessageStatus == MessageStatus.InProgress,
            cancellationToken
        );

        if (message is null)
            return;

        await ChangeMessageStatusAsync(message, cancellationToken);
    }

    private async Task<bool> ProcessOutboxAsync(PersistMessage message, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(message.DataType))
            return false;

        var messageEnvelope = JsonSerializer.Deserialize<MessageEnvelope>(message.Data);

        if (messageEnvelope is null || messageEnvelope.Message is null)
            return false;

        var data = JsonSerializer.Deserialize(
            messageEnvelope.Message.ToString() ?? string.Empty,
            typeof(IIntegrationEvent).Assembly.GetType(message.DataType)
                ?? TypeProvider.GetFirstMatchingTypeFromCurrentDomainAssembly(message.DataType)
                ?? typeof(object)
        );

        if (data is not IEvent)
            return false;

        messageEnvelope.Headers.TryGetValue(TraceParentHeader, out var traceParent);
        messageEnvelope.Headers.TryGetValue(TraceStateHeader, out var traceState);
        using var activity = ActivityContext.TryParse(
            ToHeaderValue(traceParent),
            ToHeaderValue(traceState),
            out var parent
        )
            ? OutboxActivitySource.StartActivity("Outbox dispatch", ActivityKind.Internal, parent)
            : null;

        await _publishEndpoint.Publish(
            data,
            context =>
            {
                // The outbox row id is the broker MessageId, so a re-published row is deduplicated by consumer inboxes.
                context.MessageId = message.Id;

                foreach (var header in messageEnvelope.Headers)
                {
                    if (activity is not null && header.Key is TraceParentHeader or TraceStateHeader)
                        continue;

                    var value = ToHeaderValue(header.Value);

                    if (value is not null)
                        context.Headers.Set(header.Key, value);
                }
            },
            cancellationToken
        );

        _logger.LogInformation(
            "Message with id: {MessageId} and delivery type: {DeliveryType} processed from the persistence message store.",
            message.Id,
            message.DeliveryType
        );

        return true;
    }

    protected virtual Assembly? AllowedInternalCommandAssembly => null;

    private async Task<bool> ProcessInternalAsync(PersistMessage message, CancellationToken cancellationToken)
    {
        var messageEnvelope = JsonSerializer.Deserialize<MessageEnvelope>(message.Data);

        if (messageEnvelope is null || messageEnvelope.Message is null)
            return false;

        var resolvedType = TypeProvider.GetFirstMatchingTypeFromCurrentDomainAssembly(message.DataType);
        if (resolvedType is null)
            return false;

        if (AllowedInternalCommandAssembly is not null && resolvedType.Assembly != AllowedInternalCommandAssembly)
        {
            _logger.LogWarning(
                "Rejected cross-module internal command {DataType} (id: {MessageID}) in store scoped to assembly {AllowedAssembly}.",
                message.DataType,
                message.Id,
                AllowedInternalCommandAssembly.GetName().Name
            );
            return false;
        }

        var data = JsonSerializer.Deserialize(messageEnvelope.Message.ToString() ?? string.Empty, resolvedType);

        if (data is not IInternalCommand internalCommand)
            return false;

        await _mediator.Send(internalCommand, cancellationToken);

        _logger.LogInformation(
            "InternalCommand with id: {EventID} and delivery type: {DeliveryType} processed from the persistence message store.",
            message.Id,
            message.DeliveryType
        );

        return true;
    }

    // Headers round-trip through JSON as JsonElement; brokers such as RabbitMQ only accept primitive header values.
    private static string? ToHeaderValue(object? value) =>
        value switch
        {
            null => null,
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            JsonElement element => element.GetRawText(),
            _ => value.ToString(),
        };

    private async Task<Guid> SavePersistMessageAsync(
        MessageEnvelope messageEnvelope,
        MessageDeliveryType deliveryType,
        CancellationToken cancellationToken = default,
        Guid? messageId = null
    )
    {
        Guard.Against.Null(messageEnvelope.Message, nameof(messageEnvelope.Message));

        Guid id;
        if (messageId is { } explicitId)
            id = explicitId;
        else if (messageEnvelope.Message is IEvent message)
            id = message.EventId;
        else
            id = NewId.NextGuid();

        if (
            deliveryType == MessageDeliveryType.Outbox
            && Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity
        )
        {
            var headers = new Dictionary<string, object?>(messageEnvelope.Headers, StringComparer.OrdinalIgnoreCase)
            {
                [TraceParentHeader] = activity.Id,
                [TraceStateHeader] = activity.TraceStateString,
            };
            messageEnvelope = new MessageEnvelope(messageEnvelope.Message, headers);
        }

        await _persistMessageDbContext.PersistMessage.AddAsync(
            new PersistMessage(
                id,
                messageEnvelope.Message.GetType().ToString(),
                JsonSerializer.Serialize(messageEnvelope),
                deliveryType
            ),
            cancellationToken
        );

        await _persistMessageDbContext.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Message with id: {MessageID} and delivery type: {DeliveryType} saved in persistence message store.",
            id,
            deliveryType.ToString()
        );

        return id;
    }

    private async Task ChangeMessageStatusAsync(PersistMessage message, CancellationToken cancellationToken)
    {
        message.ChangeState(MessageStatus.Processed);

        _persistMessageDbContext.PersistMessage.Update(message);

        await _persistMessageDbContext.SaveChangesAsync(cancellationToken);
    }
}

public class PersistMessageProcessor<TModule>(
    ILogger<PersistMessageProcessor<TModule>> logger,
    IMediator mediator,
    IPersistMessageDbContext<TModule> persistMessageDbContext,
    IPublishEndpoint publishEndpoint
)
    : PersistMessageProcessor(logger, mediator, persistMessageDbContext, publishEndpoint),
        IPersistMessageProcessor<TModule>
{
    protected override Assembly? AllowedInternalCommandAssembly => typeof(TModule).Assembly;
}

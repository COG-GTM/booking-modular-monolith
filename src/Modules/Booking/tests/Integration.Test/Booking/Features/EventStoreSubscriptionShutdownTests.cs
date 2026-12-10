using System.Reflection;
using BuildingBlocks.EventStoreDB.Projections;
using BuildingBlocks.EventStoreDB.Subscriptions;
using EventStore.Client;
using MediatR;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Xunit;

namespace Integration.Test.Booking.Features;

public class EventStoreSubscriptionShutdownTests
{
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task Server_error_stops_resubscription_when_shutdown_is_requested(
        bool cancelBeforeDrop,
        int expectedRetryAttempts
    )
    {
        using var shutdown = new CancellationTokenSource();
        using var client = new EventStoreClient(EventStoreClientSettings.Create("esdb://localhost:2113?tls=false"));
        var checkpoints = Substitute.For<ISubscriptionCheckpointRepository>();
        var failure = new InvalidOperationException("EventStore is unavailable");
        checkpoints.Load("default", shutdown.Token).Returns(ValueTask.FromException<ulong?>(failure));
        var logger = new RetryLogger(expectedRetryAttempts);
        var subscription = new EventStoreDBSubscriptionToAll(
            client,
            Substitute.For<IMediator>(),
            Substitute.For<IProjectionPublisher>(),
            checkpoints,
            logger
        );
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => subscription.SubscribeToAll(new EventStoreDBSubscriptionToAllOptions(), shutdown.Token)
        );

        checkpoints.ClearReceivedCalls();
        checkpoints
            .Load("default", shutdown.Token)
            .Returns(_ =>
            {
                shutdown.Cancel();
                return ValueTask.FromException<ulong?>(failure);
            });
        if (cancelBeforeDrop)
            shutdown.Cancel();

        var handleDrop = typeof(EventStoreDBSubscriptionToAll)
            .GetMethod("HandleDrop", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<StreamSubscription, SubscriptionDroppedReason, Exception?>>(subscription);
        handleDrop(null!, SubscriptionDroppedReason.ServerError, failure);

        _ = checkpoints.Received(expectedRetryAttempts).Load("default", shutdown.Token);
        Assert.Equal(expectedRetryAttempts, logger.RetryWarnings);
    }

    private sealed class RetryLogger(int maxRetryWarnings) : ILogger<EventStoreDBSubscriptionToAll>
    {
        public int RetryWarnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            if (logLevel == LogLevel.Warning)
                Assert.True(++RetryWarnings <= maxRetryWarnings, "The subscription retried after shutdown.");
        }
    }
}

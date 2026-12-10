using RabbitMQ.Client;

namespace BuildingBlocks.HealthCheck;

internal sealed class RabbitMqHealthConnection(IConnectionFactory factory) : IDisposable, IAsyncDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);
    private readonly SemaphoreSlim _gate = new(1);
    private IConnection? _connection;
    private bool _disposed;

    public async Task<IConnection> GetConnectionAsync()
    {
        using var timeout = new CancellationTokenSource(ConnectTimeout);
        await _gate.WaitAsync(timeout.Token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_connection is { IsOpen: true })
                return _connection;

            await DisposeConnectionAsync().ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            _connection = await factory.CreateConnectionAsync(timeout.Token).ConfigureAwait(false);
            return _connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        _gate.Wait();
        try
        {
            _disposed = true;
            DetachConnection()?.Dispose();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            await DisposeConnectionAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask DisposeConnectionAsync()
    {
        if (DetachConnection() is { } connection)
            await connection.DisposeAsync().ConfigureAwait(false);
    }

    private IConnection? DetachConnection()
    {
        var connection = _connection;
        _connection = null;
        return connection;
    }
}

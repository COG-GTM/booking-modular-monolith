using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using Gateway.Middleware;
using Gateway.Test.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Gateway.Test;

public sealed class GatewayRequestLoggingTests
{
    [Theory]
    [InlineData(true, HttpStatusCode.OK)]
    [InlineData(false, HttpStatusCode.Unauthorized)]
    public async Task logs_the_matched_route_for_forwarded_and_rejected_requests(
        bool authenticated,
        HttpStatusCode expectedStatus
    )
    {
        using var issuer = new TestTokenIssuer(GatewayTestHost.Issuer);
        await using var monolith = await FakeDownstream.StartAsync("monolith", issuer);
        await using var gateway = new GatewayTestHost(monolith);
        using var logs = new GatewayLogProvider();
        await using var loggingGateway = gateway.WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging => logging.AddProvider(logs))
        );
        using var client = loggingGateway.CreateClient();
        const string path = "/api/v1/flight/get-available-flights";
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (authenticated)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", issuer.CreateToken());

        using var response = await client.SendAsync(request);

        Assert.Equal(expectedStatus, response.StatusCode);
        var fields = Assert.Single(logs.Requests);
        Assert.Equal("GET", fields["Method"]);
        Assert.Equal(path, fields["Path"]);
        Assert.Equal((int)expectedStatus, fields["StatusCode"]);
        Assert.Equal("flight-api", fields["RouteId"]);
        Assert.Equal(authenticated ? "monolith" : "-", fields["ClusterId"]);
        Assert.Equal(authenticated ? monolith.BaseAddress : "-", fields["Destination"]);
        Assert.Equal(response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single(), fields["CorrelationId"]);
    }

    private sealed class GatewayLogProvider : ILoggerProvider
    {
        public ConcurrentQueue<Dictionary<string, object?>> Requests { get; } = new();

        public ILogger CreateLogger(string categoryName) =>
            new GatewayLogger(this, categoryName == typeof(RequestLoggingMiddleware).FullName);

        public void Dispose() { }

        private sealed class GatewayLogger(GatewayLogProvider provider, bool isGatewayLogger) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => isGatewayLogger && logLevel == LogLevel.Information;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter
            )
            {
                if (IsEnabled(logLevel) && state is IEnumerable<KeyValuePair<string, object?>> fields)
                    provider.Requests.Enqueue(fields.ToDictionary());
            }
        }
    }
}

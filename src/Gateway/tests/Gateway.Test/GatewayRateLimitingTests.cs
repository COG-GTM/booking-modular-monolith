using System.Net;
using Gateway.Test.Infrastructure;
using Xunit;

namespace Gateway.Test;

public sealed class GatewayRateLimitingTests : IAsyncLifetime
{
    private TestTokenIssuer _issuer = null!;
    private FakeDownstream _monolith = null!;

    public async Task InitializeAsync()
    {
        _issuer = new TestTokenIssuer(GatewayTestHost.Issuer);
        _monolith = await FakeDownstream.StartAsync("monolith", _issuer);
    }

    public async Task DisposeAsync()
    {
        await _monolith.DisposeAsync();
        _issuer.Dispose();
    }

    [Fact]
    public async Task requests_over_the_permit_limit_are_rejected_with_429()
    {
        await using var gateway = new GatewayTestHost(
            _monolith,
            new Dictionary<string, string?>
            {
                ["Gateway:RateLimiting:PermitLimit"] = "2",
                ["Gateway:RateLimiting:WindowSeconds"] = "60",
            }
        );
        using var client = gateway.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/connect/token", null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/connect/token", null)).StatusCode);

        using var limited = await client.PostAsync("/connect/token", null);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.Contains("Retry-After"));
        Assert.Equal(2, _monolith.Requests.Count);
    }
}

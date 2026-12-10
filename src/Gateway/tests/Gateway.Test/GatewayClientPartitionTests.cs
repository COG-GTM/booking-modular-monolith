using System.Net;
using System.Net.Http.Headers;
using Gateway.Test.Infrastructure;
using Xunit;

namespace Gateway.Test;

public sealed class GatewayClientPartitionTests
{
    [Fact]
    public async Task authenticated_subjects_on_the_same_connection_have_independent_budgets()
    {
        using var issuer = new TestTokenIssuer(GatewayTestHost.Issuer);
        await using var monolith = await FakeDownstream.StartAsync("monolith", issuer);
        await using var gateway = new GatewayTestHost(
            monolith,
            new Dictionary<string, string?>
            {
                ["Gateway:RateLimiting:PermitLimit"] = "1",
                ["Gateway:RateLimiting:WindowSeconds"] = "60",
            }
        );
        using var client = gateway.CreateClient();
        var firstToken = issuer.CreateToken(subject: "first-subject");
        var secondToken = issuer.CreateToken(subject: "second-subject");

        Assert.Equal(HttpStatusCode.OK, await SendAsync(firstToken));
        Assert.Equal(HttpStatusCode.TooManyRequests, await SendAsync(firstToken));
        Assert.Equal(HttpStatusCode.OK, await SendAsync(secondToken));
        Assert.Equal(HttpStatusCode.TooManyRequests, await SendAsync(secondToken));
        Assert.Equal(2, monolith.Requests.Count);

        async Task<HttpStatusCode> SendAsync(string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/flight/get-available-flights");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(request);
            return response.StatusCode;
        }
    }
}

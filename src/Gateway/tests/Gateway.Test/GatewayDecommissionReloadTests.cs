using System.Net;
using System.Net.Http.Headers;
using Gateway.Test.Infrastructure;
using Xunit;

namespace Gateway.Test;

public class GatewayDecommissionReloadTests
{
    [Fact]
    public async Task Reload_drops_a_route_repointed_to_the_decommissioned_monolith_and_restores_it_for_a_service()
    {
        using var issuer = new TestTokenIssuer(GatewayTestHost.Issuer);
        await using var monolith = await FakeDownstream.StartAsync("monolith", issuer);
        await using var flight = await FakeDownstream.StartAsync("flight-service", issuer);
        await using var gateway = new GatewayTestHost(
            monolith,
            new Dictionary<string, string?>
            {
                ["Gateway:MonolithDecommissioned"] = "true",
                ["Jwt:MetadataAddress"] = $"{flight.BaseAddress}/.well-known/openid-configuration",
                ["ReverseProxy:Routes:flight-api:ClusterId"] = "flight",
                ["ReverseProxy:Clusters:flight:Destinations:primary:Address"] = flight.BaseAddress,
            }
        );
        using var client = gateway.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", issuer.CreateToken());

        Assert.Equal(HttpStatusCode.OK, await GetFlightStatusAsync(client));

        gateway.RuntimeConfiguration.SetAndReload(
            new Dictionary<string, string?> { ["ReverseProxy:Routes:flight-api:ClusterId"] = "monolith" }
        );
        await WaitForFlightStatusAsync(client, HttpStatusCode.NotFound);

        gateway.RuntimeConfiguration.SetAndReload(
            new Dictionary<string, string?> { ["ReverseProxy:Routes:flight-api:ClusterId"] = "flight" }
        );
        await WaitForFlightStatusAsync(client, HttpStatusCode.OK);
        Assert.Empty(monolith.Requests);
    }

    private static async Task<HttpStatusCode> GetFlightStatusAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/v1/flight/get-available-flights");
        return response.StatusCode;
    }

    private static async Task WaitForFlightStatusAsync(HttpClient client, HttpStatusCode expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        HttpStatusCode actual;
        do
        {
            actual = await GetFlightStatusAsync(client);
            if (actual == expected)
                return;
            await Task.Delay(50);
        } while (DateTime.UtcNow < deadline);

        Assert.Equal(expected, actual);
    }
}

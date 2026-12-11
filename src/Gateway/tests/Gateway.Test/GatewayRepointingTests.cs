using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Gateway.Test.Infrastructure;
using Xunit;

namespace Gateway.Test;

// Acceptance: swapping a route from the monolith to an extracted service is a configuration-only change.
public sealed class GatewayRepointingTests : IAsyncLifetime
{
    private const string FlightPath = "/api/v1/flight/get-available-flights";
    private const string BookingPath = "/api/v1/booking";

    private TestTokenIssuer _issuer = null!;
    private FakeDownstream _monolith = null!;
    private FakeDownstream _flightService = null!;

    public async Task InitializeAsync()
    {
        _issuer = new TestTokenIssuer(GatewayTestHost.Issuer);
        _monolith = await FakeDownstream.StartAsync("monolith", _issuer);
        _flightService = await FakeDownstream.StartAsync("flight-service");
    }

    public async Task DisposeAsync()
    {
        await _flightService.DisposeAsync();
        await _monolith.DisposeAsync();
        _issuer.Dispose();
    }

    [Fact]
    public async Task route_can_be_pointed_at_a_service_through_startup_configuration()
    {
        await using var gateway = new GatewayTestHost(_monolith, FlightServiceRoute(_flightService.BaseAddress));
        using var client = gateway.CreateClient();

        Assert.Equal("flight-service", await GetDownstreamAsync(client, FlightPath));
        Assert.Equal("monolith", await GetDownstreamAsync(client, BookingPath));
    }

    [Fact]
    public async Task split_topology_does_not_forward_unmatched_requests_to_the_monolith()
    {
        var settings = FlightServiceRoute(_flightService.BaseAddress);
        settings["Gateway:EnableMonolithFallback"] = "false";
        await using var gateway = new GatewayTestHost(_monolith, settings);
        using var client = gateway.CreateClient();

        Assert.Equal("flight-service", await GetDownstreamAsync(client, FlightPath));
        using var apiResponse = await client.PostAsync("/api/v1/unknown", null);
        using var rootResponse = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.NotFound, apiResponse.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, rootResponse.StatusCode);
        Assert.Empty(_monolith.Requests);
    }

    [Fact]
    public async Task standalone_topology_can_proxy_booking_readiness_without_proxying_gateway_liveness()
    {
        await using var gateway = new GatewayTestHost(
            _monolith,
            new Dictionary<string, string?>
            {
                ["Gateway:ProxyReadiness"] = "true",
                ["ReverseProxy:Routes:standalone-readiness:Match:Path"] = "/health/ready",
                ["ReverseProxy:Routes:standalone-readiness:ClusterId"] = "booking-host",
                ["ReverseProxy:Routes:standalone-readiness:AuthorizationPolicy"] = "anonymous",
                ["ReverseProxy:Clusters:booking-host:Destinations:primary:Address"] = _flightService.BaseAddress,
            }
        );
        using var client = gateway.CreateClient();

        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Empty(_flightService.Requests);

        using var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("/health/ready", Assert.Single(_flightService.Requests).Path);
        Assert.Empty(_monolith.Requests);
    }

    [Fact]
    public async Task route_can_be_repointed_at_runtime_and_rolled_back_without_a_restart()
    {
        await using var gateway = new GatewayTestHost(_monolith);
        using var client = gateway.CreateClient();

        Assert.Equal("monolith", await GetDownstreamAsync(client, FlightPath));

        gateway.RuntimeConfiguration.SetAndReload(FlightServiceRoute(_flightService.BaseAddress));
        Assert.Equal("flight-service", await EventuallyAsync(client, FlightPath, "flight-service"));
        Assert.Equal("monolith", await GetDownstreamAsync(client, BookingPath));

        gateway.RuntimeConfiguration.SetAndReload(
            new Dictionary<string, string?> { ["ReverseProxy:Routes:flight-api:ClusterId"] = "monolith" }
        );
        Assert.Equal("monolith", await EventuallyAsync(client, FlightPath, "monolith"));
    }

    [Fact]
    public async Task repointed_routes_keep_enforcing_authentication()
    {
        await using var gateway = new GatewayTestHost(_monolith, FlightServiceRoute(_flightService.BaseAddress));
        using var client = gateway.CreateClient();

        using var response = await client.GetAsync(FlightPath);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_flightService.Requests);
    }

    private static Dictionary<string, string?> FlightServiceRoute(string address) =>
        new()
        {
            ["ReverseProxy:Routes:flight-api:ClusterId"] = "flight-service",
            ["ReverseProxy:Clusters:flight-service:Destinations:primary:Address"] = address,
        };

    private async Task<string> GetDownstreamAsync(HttpClient client, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _issuer.CreateToken());
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<DownstreamResponse>();
        return body!.Downstream;
    }

    // YARP applies configuration changes asynchronously after the reload token fires.
    private async Task<string> EventuallyAsync(HttpClient client, string path, string expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        string actual;
        do
        {
            actual = await GetDownstreamAsync(client, path);
            if (actual == expected)
                return actual;
            await Task.Delay(50);
        } while (DateTime.UtcNow < deadline);

        return actual;
    }

    private sealed record DownstreamResponse(string Downstream, string Path);
}

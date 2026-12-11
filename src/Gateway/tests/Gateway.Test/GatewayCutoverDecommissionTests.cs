using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Gateway.Test.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Gateway.Test;

// Verifies AB-505 wave-by-wave cutover, rollback, canary header routing, and post-decommission
// microservices configuration where the monolith cluster and fallback routes are removed.
public sealed class GatewayCutoverDecommissionTests : IAsyncLifetime
{
    private const string IdentityDiscoveryPath = "/.well-known/openid-configuration";
    private const string IdentityApiPath = "/api/v1/identity/register-user";
    private const string FlightPath = "/api/v1/flight/get-available-flights";
    private const string PassengerPath = "/api/v1/passenger/1234";
    private const string BookingPath = "/api/v1/booking";

    private TestTokenIssuer _issuer = null!;
    private FakeDownstream _monolith = null!;
    private FakeDownstream _identityService = null!;
    private FakeDownstream _flightService = null!;
    private FakeDownstream _passengerService = null!;
    private FakeDownstream _bookingService = null!;

    public async Task InitializeAsync()
    {
        _issuer = new TestTokenIssuer(GatewayTestHost.Issuer);
        _monolith = await FakeDownstream.StartAsync("monolith", _issuer);
        _identityService = await FakeDownstream.StartAsync("identity-service", _issuer);
        _flightService = await FakeDownstream.StartAsync("flight-service");
        _passengerService = await FakeDownstream.StartAsync("passenger-service");
        _bookingService = await FakeDownstream.StartAsync("booking-service");
    }

    public async Task DisposeAsync()
    {
        await _bookingService.DisposeAsync();
        await _passengerService.DisposeAsync();
        await _flightService.DisposeAsync();
        await _identityService.DisposeAsync();
        await _monolith.DisposeAsync();
        _issuer.Dispose();
    }

    [Fact]
    public async Task microservices_environment_routes_all_services_without_monolith_and_returns_404_for_unknown_paths()
    {
        await using var gateway = new MicroservicesGatewayTestHost(
            _identityService,
            _flightService,
            _passengerService,
            _bookingService
        );
        using var client = gateway.CreateClient();

        Assert.Equal("identity-service", await GetDownstreamAsync(client, IdentityApiPath));
        Assert.Equal("flight-service", await GetDownstreamAsync(client, FlightPath));
        Assert.Equal("passenger-service", await GetDownstreamAsync(client, PassengerPath));
        Assert.Equal("booking-service", await GetDownstreamAsync(client, BookingPath));

        using var discovery = await client.GetAsync(IdentityDiscoveryPath);
        Assert.Equal(HttpStatusCode.OK, discovery.StatusCode);

        // Monolith fallback routes are disabled after decommission: unknown routes return 404.
        using var unknown = await client.GetAsync("/legacy-monolith-only-page");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        using var unknownApi = new HttpRequestMessage(HttpMethod.Get, "/api/v1/unknown-module/status");
        unknownApi.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _issuer.CreateToken());
        using var unknownApiResponse = await client.SendAsync(unknownApi);
        Assert.Equal(HttpStatusCode.NotFound, unknownApiResponse.StatusCode);

        Assert.Empty(_monolith.Requests);
    }

    [Fact]
    public async Task each_cutover_wave_can_flip_to_service_and_roll_back_to_monolith_independently()
    {
        await using var gateway = new GatewayTestHost(_monolith);
        using var client = gateway.CreateClient();

        var waves = new (string RouteId, string ClusterId, string Path, FakeDownstream Service)[]
        {
            ("passenger-api", "passenger", PassengerPath, _passengerService),
            ("flight-api", "flight", FlightPath, _flightService),
            ("booking-api", "booking", BookingPath, _bookingService),
            ("identity-api", "identity", IdentityApiPath, _identityService),
        };

        var config = new Dictionary<string, string?>();
        foreach (var (_, clusterId, _, service) in waves)
            config[$"ReverseProxy:Clusters:{clusterId}:Destinations:primary:Address"] = service.BaseAddress;

        foreach (var (routeId, clusterId, path, service) in waves)
        {
            Assert.Equal("monolith", await GetDownstreamAsync(client, path));

            config[$"ReverseProxy:Routes:{routeId}:ClusterId"] = clusterId;
            gateway.RuntimeConfiguration.SetAndReload(config);
            Assert.Equal(service.Name, await EventuallyAsync(client, path, service.Name));

            // Roll back this wave to monolith and confirm recovery.
            config[$"ReverseProxy:Routes:{routeId}:ClusterId"] = "monolith";
            gateway.RuntimeConfiguration.SetAndReload(config);
            Assert.Equal("monolith", await EventuallyAsync(client, path, "monolith"));

            // Re-apply cutover for this wave before advancing to the next wave.
            config[$"ReverseProxy:Routes:{routeId}:ClusterId"] = clusterId;
            gateway.RuntimeConfiguration.SetAndReload(config);
            Assert.Equal(service.Name, await EventuallyAsync(client, path, service.Name));
        }
    }

    [Fact]
    public async Task header_based_canary_route_sends_opted_in_traffic_to_service_while_default_stays_on_monolith()
    {
        var canaryOverrides = new Dictionary<string, string?>
        {
            ["ReverseProxy:Routes:flight-api-canary:ClusterId"] = "flight",
            ["ReverseProxy:Routes:flight-api-canary:AuthorizationPolicy"] = "ApiScope",
            ["ReverseProxy:Routes:flight-api-canary:CorsPolicy"] = "gateway-cors",
            ["ReverseProxy:Routes:flight-api-canary:RateLimiterPolicy"] = "per-client",
            ["ReverseProxy:Routes:flight-api-canary:Order"] = "-10",
            ["ReverseProxy:Routes:flight-api-canary:Match:Path"] = "/api/{version}/flight/{**catch-all}",
            ["ReverseProxy:Routes:flight-api-canary:Match:Methods:0"] = "GET",
            ["ReverseProxy:Routes:flight-api-canary:Match:Methods:1"] = "HEAD",
            ["ReverseProxy:Routes:flight-api-canary:Match:Methods:2"] = "OPTIONS",
            ["ReverseProxy:Routes:flight-api-canary:Match:Headers:0:Name"] = "X-Canary-Route",
            ["ReverseProxy:Routes:flight-api-canary:Match:Headers:0:Values:0"] = "flight-service",
            ["ReverseProxy:Routes:flight-api-canary:Match:Headers:0:Mode"] = "ExactHeader",
            ["ReverseProxy:Clusters:flight:Destinations:primary:Address"] = _flightService.BaseAddress,
        };

        await using var gateway = new GatewayTestHost(_monolith, canaryOverrides);
        using var client = gateway.CreateClient();

        Assert.Equal("monolith", await GetDownstreamAsync(client, FlightPath));
        Assert.Equal(
            "flight-service",
            await GetDownstreamAsync(client, FlightPath, ("X-Canary-Route", "flight-service"))
        );

        // Write methods must stay on the active monolith owner even with the read-only canary header.
        Assert.Equal(
            "monolith",
            await SendDownstreamAsync(client, HttpMethod.Post, FlightPath, ("X-Canary-Route", "flight-service"))
        );
    }

    private Task<string> GetDownstreamAsync(
        HttpClient client,
        string path,
        params (string Name, string Value)[] extraHeaders
    ) => SendDownstreamAsync(client, HttpMethod.Get, path, extraHeaders);

    private async Task<string> SendDownstreamAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        params (string Name, string Value)[] extraHeaders
    )
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _issuer.CreateToken());
        foreach (var (name, value) in extraHeaders)
            request.Headers.Add(name, value);
        using var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<DownstreamResponse>();
        return body!.Downstream;
    }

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

    private sealed class MicroservicesGatewayTestHost(
        FakeDownstream identity,
        FakeDownstream flight,
        FakeDownstream passenger,
        FakeDownstream booking
    ) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("microservices");
            builder.UseSetting("Jwt:Authority", GatewayTestHost.Issuer);
            builder.UseSetting("Jwt:MetadataAddress", $"{identity.BaseAddress}/.well-known/openid-configuration");
            builder.UseSetting("ReverseProxy:Clusters:identity:Destinations:primary:Address", identity.BaseAddress);
            builder.UseSetting("ReverseProxy:Clusters:flight:Destinations:primary:Address", flight.BaseAddress);
            builder.UseSetting("ReverseProxy:Clusters:passenger:Destinations:primary:Address", passenger.BaseAddress);
            builder.UseSetting("ReverseProxy:Clusters:booking:Destinations:primary:Address", booking.BaseAddress);
            builder.UseSetting("Gateway:Cors:AllowedOrigins:0", GatewayTestHost.AllowedOrigin);
            builder.UseSetting("Gateway:RateLimiting:PermitLimit", "1000");
            builder.UseSetting("Gateway:RateLimiting:WindowSeconds", "60");
            builder.UseSetting("ObservabilityOptions:UseOTLPExporter", "false");
            builder.UseSetting("ObservabilityOptions:UseAspireOTLPExporter", "false");
            builder.UseSetting("ObservabilityOptions:UsePrometheusExporter", "false");
            builder.UseSetting("ObservabilityOptions:LoggingEnabled", "false");
        }
    }
}

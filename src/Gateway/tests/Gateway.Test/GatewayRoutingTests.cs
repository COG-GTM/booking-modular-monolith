using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Gateway.Test.Infrastructure;
using MassTransit.Logging;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;

namespace Gateway.Test;

public sealed class GatewayRoutingTests : IAsyncLifetime
{
    private TestTokenIssuer _issuer = null!;
    private FakeDownstream _monolith = null!;
    private GatewayTestHost _gateway = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _issuer = new TestTokenIssuer(GatewayTestHost.Issuer);
        _monolith = await FakeDownstream.StartAsync("monolith", _issuer);
        _gateway = new GatewayTestHost(_monolith);
        _client = _gateway.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _gateway.DisposeAsync();
        await _monolith.DisposeAsync();
        _issuer.Dispose();
    }

    [Theory]
    [InlineData("GET", "/api/v1/flight/3c5c0000-97c6-fc34-2eb9-08db322230c9")]
    [InlineData("POST", "/api/v1/flight")]
    [InlineData("GET", "/api/v1/passenger/4c5c0000-97c6-fc34-2eb9-08db322230c9")]
    [InlineData("POST", "/api/v1/booking")]
    [InlineData("POST", "/api/v1/identity/register-user")]
    public async Task authenticated_module_requests_are_forwarded_to_the_monolith(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _issuer.CreateToken());

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<DownstreamResponse>();
        Assert.Equal("monolith", body!.Downstream);
        Assert.Equal(path, body.Path);
        var forwarded = Assert.Single(_monolith.Requests);
        Assert.Equal(method, forwarded.Method);
        Assert.StartsWith("Bearer ", forwarded.Headers["Authorization"], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/api/v1/flight/3c5c0000-97c6-fc34-2eb9-08db322230c9")]
    [InlineData("/api/v1/booking")]
    [InlineData("/api/v2/unknown-module")]
    public async Task module_requests_without_a_token_are_rejected_at_the_gateway(string path)
    {
        using var response = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_monolith.Requests);
    }

    [Fact]
    public async Task tokens_from_another_issuer_are_rejected()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/flight/get-available-flights");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            _issuer.CreateToken(issuer: "https://attacker.example.com")
        );

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(_monolith.Requests);
    }

    [Fact]
    public async Task tokens_without_the_api_scope_are_forbidden()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/flight/get-available-flights");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            _issuer.CreateToken(scopes: ["openid"])
        );

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(_monolith.Requests);
    }

    [Theory]
    [InlineData("POST", "/connect/token")]
    [InlineData("GET", "/")]
    [InlineData("GET", "/openapi/v1.json")]
    public async Task identity_and_public_endpoints_are_forwarded_anonymously(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var forwarded = Assert.Single(_monolith.Requests);
        Assert.Equal(path, forwarded.Path);
    }

    [Theory]
    [InlineData("/connect/token", false)]
    [InlineData("/.well-known/webfinger", false)]
    [InlineData("/api/v1/flight/get-available-flights", true)]
    [InlineData("/openapi/v1.json", false)]
    public async Task routes_preserve_the_public_host_for_generated_urls(string path, bool authenticated)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (authenticated)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _issuer.CreateToken());
        }

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("localhost", Assert.Single(_monolith.Requests).Headers["Host"]);
    }

    [Fact]
    public async Task correlation_id_and_trace_context_are_propagated()
    {
        const string traceId = "4bf92f3577b34da6a3ce929d0e0e4736";
        var correlationId = Guid.NewGuid();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/flight/get-available-flights");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _issuer.CreateToken());
        request.Headers.Add("traceparent", $"00-{traceId}-00f067aa0ba902b7-01");
        request.Headers.Add("correlationId", correlationId.ToString());

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var forwarded = Assert.Single(_monolith.Requests);
        Assert.Equal(correlationId.ToString("N"), forwarded.Headers["correlationId"]);
        Assert.Equal(correlationId.ToString("N"), response.Headers.GetValues("correlationId").Single());
        var traceparent = forwarded.Headers["traceparent"].Split('-');
        Assert.Equal(traceId, traceparent[1]);
        Assert.NotEqual("00f067aa0ba902b7", traceparent[2]);
        Assert.Equal("localhost", forwarded.Headers["X-Forwarded-Host"]);
    }

    [Fact]
    public async Task invalid_correlation_ids_are_replaced_with_a_guid()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("correlationId", "not-a-guid");

        using var response = await _client.SendAsync(request);

        var forwarded = Assert.Single(_monolith.Requests);
        Assert.True(Guid.TryParse(forwarded.Headers["correlationId"], out _));
        Assert.NotEqual("not-a-guid", forwarded.Headers["correlationId"]);
    }

    [Fact]
    public async Task cors_preflight_is_answered_by_the_gateway_for_allowed_origins()
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/booking");
        request.Headers.Add("Origin", GatewayTestHost.AllowedOrigin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(GatewayTestHost.AllowedOrigin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Empty(_monolith.Requests);
    }

    [Fact]
    public async Task cors_headers_are_not_issued_for_unknown_origins()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Origin", "https://evil.example.com");

        using var response = await _client.SendAsync(request);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Theory]
    [InlineData("/gateway/health")]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task gateway_health_endpoint_is_served_locally(string path)
    {
        using var response = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(_monolith.Requests);
    }

    [Fact]
    public async Task gateway_forwards_the_w3c_trace_with_a_new_parent_span()
    {
        var traceId = ActivityTraceId.CreateRandom();
        var parentId = ActivitySpanId.CreateRandom();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("traceparent", $"00-{traceId}-{parentId}-01");

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var forwarded = Assert.Single(_monolith.Requests).Headers["traceparent"];
        Assert.True(ActivityContext.TryParse(forwarded, null, out var context));
        Assert.Equal(traceId, context.TraceId);
        Assert.NotEqual(parentId, context.SpanId);
    }

    [Fact]
    public async Task grpc_health_requests_are_not_exported_as_server_spans()
    {
        var processor = new ServerSpanProcessor();
        await using var gateway = _gateway.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddOpenTelemetry().WithTracing(tracing => tracing.AddProcessor(processor))
            )
        );
        using var client = gateway.CreateClient();

        var probeTrace = ActivityTraceId.CreateRandom();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/grpc.health.v1.Health/Check");
        request.Headers.Add("traceparent", $"00-{probeTrace}-{ActivitySpanId.CreateRandom()}-01");
        using var probe = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, probe.StatusCode);

        var ordinaryTrace = ActivityTraceId.CreateRandom();
        using var ordinaryRequest = new HttpRequestMessage(HttpMethod.Get, "/");
        ordinaryRequest.Headers.Add("traceparent", $"00-{ordinaryTrace}-{ActivitySpanId.CreateRandom()}-01");
        using var ordinaryResponse = await client.SendAsync(ordinaryRequest);
        Assert.Equal(HttpStatusCode.OK, ordinaryResponse.StatusCode);

        Assert.DoesNotContain(probeTrace, processor.Traces);
        Assert.Contains(ordinaryTrace, processor.Traces);
    }

    [Fact]
    public void gateway_uses_named_telemetry_resources_and_listens_to_messaging()
    {
        var resource = _gateway.Services.GetRequiredService<TracerProvider>().GetResource().Attributes.ToDictionary();
        using var source = new ActivitySource(DiagnosticHeaders.DefaultListenerName);

        Assert.Equal("booking-gateway", resource["service.name"]);
        Assert.Equal("test", resource["deployment.environment.name"]);
        Assert.NotEqual("unknown", resource["service.version"]);
        Assert.True(source.HasListeners());
    }

    private sealed class ServerSpanProcessor : BaseProcessor<Activity>
    {
        public ConcurrentQueue<ActivityTraceId> Traces { get; } = new();

        public override void OnEnd(Activity activity)
        {
            if (activity.Kind == ActivityKind.Server)
                Traces.Enqueue(activity.TraceId);
        }
    }

    private sealed record DownstreamResponse(string Downstream, string Path);
}

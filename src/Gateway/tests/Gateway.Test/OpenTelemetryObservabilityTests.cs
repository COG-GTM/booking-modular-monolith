using System.Diagnostics;
using System.Net;
using BuildingBlocks.OpenTelemetryCollector;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;

namespace Gateway.Test;

public sealed class OpenTelemetryObservabilityTests
{
    [Theory]
    [InlineData("otel-override", "configured-name", "otel-override")]
    [InlineData(null, "configured-name", "configured-name")]
    [InlineData(null, null, "fallback-app")]
    public async Task ServiceNameResolvesFromOtelEnvThenOptionsThenApplicationName(
        string? otelServiceName,
        string? configuredServiceName,
        string expectedServiceName
    )
    {
        var builder = CreateBuilder(Environments.Staging, applicationName: "fallback-app");
        builder.Configuration["OTEL_SERVICE_NAME"] = otelServiceName;
        builder.Configuration["ObservabilityOptions:ServiceName"] = configuredServiceName;
        builder.AddCustomObservability();

        await using var app = builder.Build();
        var attributes = app
            .Services.GetRequiredService<TracerProvider>()
            .GetResource()
            .Attributes.ToDictionary(pair => pair.Key, pair => pair.Value);

        Assert.Equal(expectedServiceName, attributes["service.name"]);
        Assert.Equal(Environments.Staging, attributes["service.environment"]);
        Assert.Equal(Environments.Staging, attributes["deployment.environment.name"]);
    }

    [Fact]
    public async Task AddCustomObservabilityListensToBookingOutboxSourceAndInitializesOtlpDefaults()
    {
        var defaults = new ObservabilityOptions();
        Assert.NotNull(defaults.OTLPOptions);
        Assert.NotNull(defaults.AspireDashboardOTLPOptions);

        var builder = CreateBuilder(Environments.Production);
        builder.AddCustomObservability();

        await using var app = builder.Build();
        _ = app.Services.GetRequiredService<TracerProvider>();
        using var outboxSource = new ActivitySource("Booking.Outbox");

        Assert.True(outboxSource.HasListeners());
    }

    [Theory]
    [InlineData("/health", true)]
    [InlineData("/health/live", true)]
    [InlineData("/health/ready", true)]
    [InlineData("/alive", true)]
    [InlineData("/metrics", true)]
    [InlineData("/grpc.health.v1.Health/Check", true)]
    [InlineData("/gateway/health", true)]
    [InlineData("/api/ping", false)]
    public async Task UseCustomObservabilityDisablesMetricsAndTracingForProbePathsOnly(string path, bool isProbe)
    {
        var builder = CreateBuilder(Environments.Development);
        builder.AddCustomObservability();

        await using var app = builder.Build();
        var capturedDisabled = false;
        var activityRecorded = false;
        app.Use(
            async (context, next) =>
            {
                var feature = new StubHttpMetricsTagsFeature();
                context.Features.Set<IHttpMetricsTagsFeature>(feature);
                await next(context);
                capturedDisabled = feature.MetricsDisabled;
            }
        );
        app.UseCustomObservability();
        app.MapGet(
            "{**catchAll}",
            () =>
            {
                activityRecorded = Activity.Current is { IsAllDataRequested: true, Recorded: true };
                return Results.Ok("ok");
            }
        );
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(isProbe, capturedDisabled);
        Assert.Equal(!isProbe, activityRecorded);
    }

    [Theory]
    [InlineData(true, true, HttpStatusCode.OK)]
    [InlineData(false, true, HttpStatusCode.NotFound)]
    public async Task UseCustomObservabilityMapsPrometheusEndpointOnlyWhenMetricsAndPrometheusAreEnabled(
        bool metricsEnabled,
        bool usePrometheusExporter,
        HttpStatusCode expectedStatus
    )
    {
        var builder = CreateBuilder(Environments.Production);
        builder.Configuration["ObservabilityOptions:MetricsEnabled"] = metricsEnabled.ToString();
        builder.Configuration["ObservabilityOptions:UsePrometheusExporter"] = usePrometheusExporter.ToString();
        builder.AddCustomObservability();

        await using var app = builder.Build();
        app.UseCustomObservability();
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/metrics");

        Assert.Equal(expectedStatus, response.StatusCode);
    }

    [Fact]
    public async Task DevelopmentSamplerRespectsUnsampledIncomingTraceParentAndSamplesRootRequests()
    {
        var builder = CreateBuilder(Environments.Development);
        builder.AddCustomObservability();

        await using var app = builder.Build();
        var recordedFlags = new List<bool>();
        app.UseCustomObservability();
        app.MapGet(
            "/api/ping",
            () =>
            {
                recordedFlags.Add(Activity.Current is { IsAllDataRequested: true, Recorded: true });
                return Results.Ok("pong");
            }
        );
        await app.StartAsync();
        using var client = app.GetTestClient();

        var unsampledTraceId = ActivityTraceId.CreateRandom();
        var unsampledSpanId = ActivitySpanId.CreateRandom();
        using (var unsampledRequest = new HttpRequestMessage(HttpMethod.Get, "/api/ping"))
        {
            unsampledRequest.Headers.Add("traceparent", $"00-{unsampledTraceId}-{unsampledSpanId}-00");
            using var unsampledResponse = await client.SendAsync(unsampledRequest);
            Assert.Equal(HttpStatusCode.OK, unsampledResponse.StatusCode);
        }

        using (var rootResponse = await client.GetAsync("/api/ping"))
        {
            Assert.Equal(HttpStatusCode.OK, rootResponse.StatusCode);
        }

        Assert.Equal([false, true], recordedFlags);
    }

    private static WebApplicationBuilder CreateBuilder(string environmentName, string? applicationName = null)
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = environmentName, ApplicationName = applicationName }
        );
        builder.WebHost.UseTestServer();
        builder.Configuration["ObservabilityOptions:InstrumentationName"] = "otel_test";
        builder.Configuration["ObservabilityOptions:UsePrometheusExporter"] = "false";
        builder.Configuration["ObservabilityOptions:UseOTLPExporter"] = "false";
        builder.Configuration["ObservabilityOptions:UseAspireOTLPExporter"] = "false";
        return builder;
    }

    private sealed class StubHttpMetricsTagsFeature : IHttpMetricsTagsFeature
    {
        public ICollection<KeyValuePair<string, object?>> Tags { get; } = [];
        public bool MetricsDisabled { get; set; }
    }
}

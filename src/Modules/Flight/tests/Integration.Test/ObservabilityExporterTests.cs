using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using BuildingBlocks.OpenTelemetryCollector;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Xunit;

namespace Integration.Test;

public class ObservabilityExporterTests
{
    [Fact]
    public async Task collector_and_aspire_dashboard_receive_logs_metrics_and_traces_at_distinct_otlp_endpoints()
    {
        const string collector = "http://collector.test:14317";
        const string dashboard = "http://dashboard.test:14319";
        const string instrumentationName = "otlp-exporter-test";
        var collectorRequests = new ConcurrentBag<Uri>();
        var dashboardRequests = new ConcurrentBag<Uri>();
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ObservabilityOptions:InstrumentationName"] = instrumentationName,
                ["ObservabilityOptions:UsePrometheusExporter"] = "false",
                ["ObservabilityOptions:UseOTLPExporter"] = "true",
                ["ObservabilityOptions:UseAspireOTLPExporter"] = "true",
                ["ObservabilityOptions:OTLPOptions:OTLPGrpcExporterEndpoint"] = collector,
                ["ObservabilityOptions:AspireDashboardOTLPOptions:OTLPGrpcExporterEndpoint"] = dashboard,
            }
        );
        using var collectorClient = new HttpClient(new RecordingHandler(collectorRequests));
        using var dashboardClient = new HttpClient(new RecordingHandler(dashboardRequests));
        builder.Services.PostConfigure<OtlpExporterOptions>(options =>
            options.HttpClientFactory = () => collectorClient
        );
        builder.Services.PostConfigure<OtlpExporterOptions>(
            "aspire-dashboard",
            options => options.HttpClientFactory = () => dashboardClient
        );
        builder.AddCustomObservability();
        using var meter = new Meter(instrumentationName);
        using var activitySource = new ActivitySource(instrumentationName);
        await using (var app = builder.Build())
        {
            var metrics = app.Services.GetRequiredService<MeterProvider>();
            var tracer = app.Services.GetRequiredService<TracerProvider>();

            meter.CreateCounter<int>("test.counter").Add(1);
            using (var activity = activitySource.StartActivity("test.activity"))
            {
                Assert.NotNull(activity);
            }
            app.Logger.LogInformation("OTLP exporter test");
            Assert.True(metrics.ForceFlush(5000));
            Assert.True(tracer.ForceFlush(5000));
        }

        foreach (
            var path in new[]
            {
                "/opentelemetry.proto.collector.logs.v1.LogsService/Export",
                "/opentelemetry.proto.collector.metrics.v1.MetricsService/Export",
                "/opentelemetry.proto.collector.trace.v1.TraceService/Export",
            }
        )
        {
            Assert.Contains(new Uri(collector + path), collectorRequests);
            Assert.Contains(new Uri(dashboard + path), dashboardRequests);
        }
    }

    private sealed class RecordingHandler(ConcurrentBag<Uri> requests) : HttpMessageHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            requests.Add(request.RequestUri!);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");
            response.TrailingHeaders.Add("grpc-status", "0");
            return response;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromResult(Send(request, cancellationToken));
    }
}

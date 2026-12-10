using System.Diagnostics;
using Yarp.ReverseProxy.Model;

namespace Gateway.Middleware;

public sealed partial class RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var startedAt = Stopwatch.GetTimestamp();

        try
        {
            await next(context);
        }
        finally
        {
            var proxy = context.Features.Get<IReverseProxyFeature>();
            // Requests rejected before proxying (401/403/429) still carry the matched route on the endpoint.
            var route = proxy?.Route ?? context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>();

            LogRequest(
                logger,
                context.Request.Method,
                context.Request.Path.Value ?? "/",
                context.Response.StatusCode,
                Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
                route?.Config.RouteId ?? "-",
                proxy?.Cluster?.Config.ClusterId ?? "-",
                proxy?.ProxiedDestination?.Model.Config.Address ?? "-",
                context.Items[CorrelationIdMiddleware.HeaderName] as string ?? "-",
                Activity.Current?.TraceId.ToString() ?? "-"
            );
        }
    }

    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Information,
        Message = "Gateway {Method} {Path} -> {StatusCode} in {ElapsedMs:0.0} ms (route {RouteId}, cluster {ClusterId}, destination {Destination}, correlationId {CorrelationId}, traceId {TraceId})"
    )]
    private static partial void LogRequest(
        ILogger logger,
        string method,
        string path,
        int statusCode,
        double elapsedMs,
        string routeId,
        string clusterId,
        string destination,
        string correlationId,
        string traceId
    );
}

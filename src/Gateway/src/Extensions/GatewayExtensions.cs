using System.Globalization;
using System.Threading.RateLimiting;
using BuildingBlocks.Jwt;
using BuildingBlocks.Web;
using Gateway.Middleware;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Primitives;
using Yarp.ReverseProxy.Configuration;

namespace Gateway.Extensions;

public static class GatewayExtensions
{
    public const string HealthPath = "/gateway/health";
    private const string ReverseProxySection = "ReverseProxy";

    public static WebApplicationBuilder AddGateway(this WebApplicationBuilder builder)
    {
        var gatewayOptions = builder.Configuration.GetOptions<GatewayOptions>(GatewayOptions.SectionName);

        builder.AddServiceDefaults();

        builder.Services.AddJwt();
        builder.Services.AddGatewayCors(gatewayOptions.Cors);
        builder.Services.AddGatewayRateLimiting(gatewayOptions.RateLimiting);

        // Routes and clusters are config-driven and reloaded on change, so repointing a path prefix
        // from the monolith to an extracted service is a configuration-only change.
        builder.Services.AddReverseProxy().LoadFromConfig(builder.Configuration.GetSection(ReverseProxySection));

        if (gatewayOptions.MonolithDecommissioned)
        {
            var existingDescriptor = builder.Services.LastOrDefault(d => d.ServiceType == typeof(IProxyConfigProvider));
            if (existingDescriptor is not null)
            {
                builder.Services.Remove(existingDescriptor);
                builder.Services.AddSingleton<IProxyConfigProvider>(sp =>
                {
                    var inner =
                        existingDescriptor.ImplementationInstance as IProxyConfigProvider
                        ?? (
                            existingDescriptor.ImplementationFactory is not null
                                ? (IProxyConfigProvider)existingDescriptor.ImplementationFactory(sp)
                                : (IProxyConfigProvider)
                                    ActivatorUtilities.CreateInstance(sp, existingDescriptor.ImplementationType!)
                        );
                    return new MonolithDecommissionedProxyConfigProvider(inner);
                });
            }
        }

        return builder;
    }

    public static WebApplication UseGateway(this WebApplication app)
    {
        var proxyReadiness = app.Configuration.GetValue<bool>("Gateway:ProxyReadiness");
        app.UseServiceDefaults(mapReadiness: !proxyReadiness);

        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseMiddleware<RequestLoggingMiddleware>();

        app.UseRouting();
        app.UseCors();
        app.UseAuthentication();
        app.UseRateLimiter();
        app.UseAuthorization();

        app.MapHealthChecks(HealthPath);
        app.MapReverseProxy();

        if (!app.Configuration.GetValue("Gateway:EnableMonolithFallback", true))
            app.Map("/{**path}", () => Results.NotFound()).WithOrder(50);

        return app;
    }

    private static IServiceCollection AddGatewayCors(this IServiceCollection services, GatewayCorsOptions options)
    {
        return services.AddCors(cors =>
            cors.AddPolicy(
                GatewayPolicies.Cors,
                policy =>
                {
                    if (options.AllowedOrigins.Contains("*", StringComparer.Ordinal))
                        policy.AllowAnyOrigin();
                    else
                        policy.WithOrigins(options.AllowedOrigins);

                    if (options.AllowedMethods.Length == 0)
                        policy.AllowAnyMethod();
                    else
                        policy.WithMethods(options.AllowedMethods);

                    if (options.AllowedHeaders.Length == 0)
                        policy.AllowAnyHeader();
                    else
                        policy.WithHeaders(options.AllowedHeaders);

                    policy.WithExposedHeaders([CorrelationIdMiddleware.HeaderName, .. options.ExposedHeaders]);

                    if (options.AllowCredentials)
                        policy.AllowCredentials();
                }
            )
        );
    }

    private static IServiceCollection AddGatewayRateLimiting(
        this IServiceCollection services,
        GatewayRateLimitingOptions options
    )
    {
        return services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter = (
                        (int)Math.Ceiling(retryAfter.TotalSeconds)
                    ).ToString(CultureInfo.InvariantCulture);
                }

                return ValueTask.CompletedTask;
            };

            limiter.AddPolicy(
                GatewayPolicies.RateLimiter,
                httpContext =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        GetClientPartitionKey(httpContext),
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = options.PermitLimit,
                            Window = TimeSpan.FromSeconds(options.WindowSeconds),
                            QueueLimit = options.QueueLimit,
                            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                            AutoReplenishment = true,
                        }
                    )
            );
        });
    }

    // Authenticated callers are limited per subject, anonymous callers per remote IP.
    private static string GetClientPartitionKey(HttpContext httpContext)
    {
        var subject =
            httpContext.User.Identity?.IsAuthenticated == true ? httpContext.User.FindFirst("sub")?.Value : null;

        return subject is not null
            ? $"sub:{subject}"
            : $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
    }

    private sealed class MonolithDecommissionedProxyConfigProvider(IProxyConfigProvider inner) : IProxyConfigProvider
    {
        private const string MonolithClusterId = "monolith";

        public IProxyConfig GetConfig()
        {
            var config = inner.GetConfig();
            var routes = config
                .Routes.Where(r => !string.Equals(r.ClusterId, MonolithClusterId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var clusters = config
                .Clusters.Where(c => !string.Equals(c.ClusterId, MonolithClusterId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            return new FilteredProxyConfig(routes, clusters, config.ChangeToken);
        }

        private sealed class FilteredProxyConfig(
            IReadOnlyList<RouteConfig> routes,
            IReadOnlyList<ClusterConfig> clusters,
            IChangeToken changeToken
        ) : IProxyConfig
        {
            public IReadOnlyList<RouteConfig> Routes { get; } = routes;

            public IReadOnlyList<ClusterConfig> Clusters { get; } = clusters;

            public IChangeToken ChangeToken { get; } = changeToken;
        }
    }
}

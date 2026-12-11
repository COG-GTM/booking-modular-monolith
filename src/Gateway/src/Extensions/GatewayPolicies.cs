namespace Gateway.Extensions;

// Names referenced from ReverseProxy:Routes:*:CorsPolicy / RateLimiterPolicy in configuration.
public static class GatewayPolicies
{
    public const string Cors = "gateway-cors";
    public const string RateLimiter = "per-client";
}

namespace Gateway.Extensions;

public sealed class GatewayOptions
{
    public const string SectionName = "Gateway";

    public GatewayCorsOptions Cors { get; set; } = new();

    public GatewayRateLimitingOptions RateLimiting { get; set; } = new();

    // When true, routes targeting the legacy "monolith" cluster and the cluster itself are dropped.
    public bool MonolithDecommissioned { get; set; }
}

public sealed class GatewayCorsOptions
{
    public string[] AllowedOrigins { get; set; } = [];

    // Empty means any method / any header.
    public string[] AllowedMethods { get; set; } = [];

    public string[] AllowedHeaders { get; set; } = [];

    public string[] ExposedHeaders { get; set; } = [];

    public bool AllowCredentials { get; set; }
}

public sealed class GatewayRateLimitingOptions
{
    public int PermitLimit { get; set; } = 100;

    public int WindowSeconds { get; set; } = 10;

    public int QueueLimit { get; set; }
}

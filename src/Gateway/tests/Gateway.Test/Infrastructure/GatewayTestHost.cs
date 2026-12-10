using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Gateway.Test.Infrastructure;

public sealed class GatewayTestHost : WebApplicationFactory<Program>
{
    public const string Issuer = "https://identity.gateway-tests.local";
    public const string AllowedOrigin = "https://app.example.com";

    private readonly Dictionary<string, string?> _settings;

    public GatewayTestHost(FakeDownstream monolith, IReadOnlyDictionary<string, string?>? overrides = null)
    {
        _settings = new Dictionary<string, string?>
        {
            ["Jwt:Authority"] = Issuer,
            ["Jwt:MetadataAddress"] = $"{monolith.BaseAddress}/.well-known/openid-configuration",
            ["ReverseProxy:Clusters:monolith:Destinations:primary:Address"] = monolith.BaseAddress,
            ["Gateway:Cors:AllowedOrigins:0"] = AllowedOrigin,
            ["Gateway:RateLimiting:PermitLimit"] = "1000",
            ["Gateway:RateLimiting:WindowSeconds"] = "60",
            ["ObservabilityOptions:UseOTLPExporter"] = "false",
            ["ObservabilityOptions:UseAspireOTLPExporter"] = "false",
            ["ObservabilityOptions:UsePrometheusExporter"] = "false",
            ["ObservabilityOptions:LoggingEnabled"] = "false",
        };

        foreach (var (key, value) in overrides ?? new Dictionary<string, string?>())
            _settings[key] = value;
    }

    private readonly MutableConfigurationSource _runtimeConfiguration = new();

    public MutableConfigurationProvider RuntimeConfiguration => _runtimeConfiguration.Provider;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("test");

        foreach (var (key, value) in _settings)
            builder.UseSetting(key, value);

        builder.ConfigureAppConfiguration(config => config.Add(_runtimeConfiguration));
    }
}

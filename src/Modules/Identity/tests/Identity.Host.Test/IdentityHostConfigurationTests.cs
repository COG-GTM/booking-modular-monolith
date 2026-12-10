using Microsoft.Extensions.Configuration;
using Xunit;

namespace Identity.Host.Test;

public sealed class IdentityHostConfigurationTests
{
    [Fact]
    public void Local_listener_matches_the_configured_issuer_and_jwt_authority()
    {
        var launchUrl = LoadHostConfiguration("Identity", "Properties/launchSettings.json")[
            "profiles:Identity.Host:applicationUrl"
        ];
        var configuration = LoadHostConfiguration("Identity");

        Assert.Equal("http://localhost:5204", launchUrl);
        Assert.Equal(launchUrl, configuration["AuthOptions:IssuerUri"]);
        Assert.Equal(launchUrl, configuration["Jwt:Authority"]);
    }

    [Theory]
    [InlineData("Passenger")]
    [InlineData("Flight")]
    public void Local_listener_does_not_reuse_another_hosts_port(string module)
    {
        var launchUrl = LoadHostConfiguration("Identity", "Properties/launchSettings.json")[
            "profiles:Identity.Host:applicationUrl"
        ];
        var identityPort = new Uri(launchUrl!).Port;
        var endpoints = LoadHostConfiguration(module).GetSection("Kestrel:Endpoints");

        Assert.NotEqual(identityPort, new Uri(endpoints["Http:Url"]!).Port);
        Assert.NotEqual(identityPort, new Uri(endpoints["Grpc:Url"]!).Port);
    }

    private static IConfiguration LoadHostConfiguration(string module, string fileName = "appsettings.json")
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "booking-modular-monolith.sln")))
        {
            directory =
                directory.Parent ?? throw new InvalidOperationException("Could not locate the repository root.");
        }

        return new ConfigurationBuilder()
            .SetBasePath(directory.FullName)
            .AddJsonFile($"src/Modules/{module}/Host/{fileName}")
            .Build();
    }
}

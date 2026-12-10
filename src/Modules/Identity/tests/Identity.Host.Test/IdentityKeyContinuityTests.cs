using Duende.IdentityServer.Stores;
using Identity.Extensions.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Identity.Host.Test;

public class IdentityKeyContinuityTests
{
    [Fact]
    public async Task ReusesTheConfiguredSigningKeyAcrossHosts()
    {
        var directory = Directory.CreateTempSubdirectory("identity-signing-key-");
        try
        {
            var path = Path.Combine(directory.FullName, "shared-signing.jwk");
            var settings = new Dictionary<string, string?> { ["AuthOptions:SigningKeyPath"] = path };
            await using var first = CreateProvider(directory.CreateSubdirectory("first"), settings);
            await using var second = CreateProvider(directory.CreateSubdirectory("second"), settings);

            var firstKey = await first.GetRequiredService<ISigningCredentialStore>().GetSigningCredentialsAsync();
            var secondKey = await second.GetRequiredService<ISigningCredentialStore>().GetSigningCredentialsAsync();

            Assert.True(File.Exists(path));
            Assert.Equal(firstKey.Key.KeyId, secondKey.Key.KeyId);
            Assert.Equal(firstKey.Key.ComputeJwkThumbprint(), secondKey.Key.ComputeJwkThumbprint());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CanUnprotectDataFromAHostWithADifferentContentRoot()
    {
        var directory = Directory.CreateTempSubdirectory("identity-data-protection-");
        try
        {
            var keyRingPath = Path.Combine(directory.FullName, "shared-key-ring");
            var settings = new Dictionary<string, string?>
            {
                ["AuthOptions:SigningKeyPath"] = Path.Combine(directory.FullName, "shared-signing.jwk"),
                ["AuthOptions:DataProtectionKeysPath"] = keyRingPath,
                ["AuthOptions:DataProtectionApplicationName"] = "Booking.Identity",
            };
            await using var first = CreateProvider(directory.CreateSubdirectory("first"), settings);
            var firstProtector = first.GetRequiredService<IDataProtectionProvider>().CreateProtector("identity-test");
            const string payload = "handoff payload";
            var protectedPayload = firstProtector.Protect(payload);

            await using var second = CreateProvider(directory.CreateSubdirectory("second"), settings);
            var secondProtector = second.GetRequiredService<IDataProtectionProvider>().CreateProtector("identity-test");

            Assert.NotEmpty(Directory.EnumerateFiles(keyRingPath, "key-*.xml"));
            Assert.Equal(payload, secondProtector.Unprotect(protectedPayload));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static ServiceProvider CreateProvider(DirectoryInfo contentRoot, Dictionary<string, string?> settings)
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { ContentRootPath = contentRoot.FullName }
        );
        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddCustomIdentityServer();
        return builder.Services.BuildServiceProvider();
    }
}

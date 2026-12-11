using System.Security.Claims;
using Identity.Extensions.Infrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Identity.Host.Test;

public class IdentityCookieCompatibilityTests
{
    [Fact]
    public void PreservesLegacyCookieDiscriminatorUnlessExplicitlyOverridden()
    {
        var keys = Directory.CreateTempSubdirectory("identity-cookie-keys-");
        try
        {
            var legacy = WebApplication.CreateBuilder();
            legacy.Services.AddDataProtection().PersistKeysToFileSystem(keys);
            legacy.AddCustomIdentityServer();
            using var legacyServices = legacy.Services.BuildServiceProvider();
            var scheme = IdentityConstants.ApplicationScheme;
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(scheme)), scheme);
            var cookie = GetTicketFormat(legacyServices).Protect(ticket);

            var compatible = WebApplication.CreateBuilder();
            compatible.Configuration["AuthOptions:DataProtectionKeysPath"] = keys.FullName;
            compatible.AddCustomIdentityServer();
            using var compatibleServices = compatible.Services.BuildServiceProvider();
            Assert.NotNull(GetTicketFormat(compatibleServices).Unprotect(cookie));

            var optedIn = WebApplication.CreateBuilder();
            optedIn.Configuration["AuthOptions:DataProtectionKeysPath"] = keys.FullName;
            optedIn.Configuration["AuthOptions:DataProtectionApplicationName"] = "Other.Identity.Cookie.Scope";
            optedIn.AddCustomIdentityServer();
            using var optedInServices = optedIn.Services.BuildServiceProvider();
            Assert.Null(GetTicketFormat(optedInServices).Unprotect(cookie));
        }
        finally
        {
            keys.Delete(recursive: true);
        }
    }

    private static ISecureDataFormat<AuthenticationTicket> GetTicketFormat(IServiceProvider services) =>
        services
            .GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
            .Get(IdentityConstants.ApplicationScheme)
            .TicketDataFormat;
}

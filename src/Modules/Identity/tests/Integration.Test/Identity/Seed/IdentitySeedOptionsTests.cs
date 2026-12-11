using FluentAssertions;
using Identity.Data.Seed;
using Identity.Extensions.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Integration.Test.Identity.Seed;

public class IdentitySeedOptionsTests
{
    [Fact]
    public void should_bind_independent_seed_passwords_from_the_identity_seed_options_section()
    {
        var adminPassword = Guid.NewGuid().ToString("N");
        var userPassword = Guid.NewGuid().ToString("N");
        var builder = WebApplication.CreateBuilder();
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["IdentitySeedOptions:AdminPassword"] = adminPassword,
                ["IdentitySeedOptions:UserPassword"] = userPassword,
            }
        );

        builder.AddIdentityModules();
        using var provider = builder.Services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<IdentitySeedOptions>>().Value;

        options.AdminPassword.Should().Be(adminPassword);
        options.UserPassword.Should().Be(userPassword);
    }
}

using Api;
using BuildingBlocks.Constants;
using BuildingBlocks.Contracts.EventBus.Messages;
using BuildingBlocks.Core;
using BuildingBlocks.TestBase;
using FluentAssertions;
using Identity.Data;
using Identity.Data.Seed;
using Identity.Identity.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Integration.Test.Identity.Seed;

public class IdentityDataSeederPartialConfigurationTests(
    TestWriteFixture<Program, IdentityContext> integrationTestFactory
) : IdentityIntegrationTestBase(integrationTestFactory)
{
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(true, " \t")]
    [InlineData(false, " \t")]
    public async Task should_seed_only_the_user_with_a_configured_password(bool configureAdmin, string? unconfigured)
    {
        using var scope = Fixture.ServiceProvider.CreateScope();
        var services = scope.ServiceProvider;
        var context = services.GetRequiredService<IdentityContext>();
        await context.Users.ExecuteDeleteAsync();

        var password = Guid.NewGuid().ToString("N");
        var options = new IdentitySeedOptions
        {
            AdminPassword = configureAdmin ? password : unconfigured!,
            UserPassword = configureAdmin ? unconfigured! : password,
        };
        var events = Substitute.For<IEventDispatcher>();
        var seeder = ActivatorUtilities.CreateInstance<IdentityDataSeeder>(services, Options.Create(options), events);

        await seeder.SeedAllAsync();

        var userManager = services.GetRequiredService<UserManager<User>>();
        var user = await userManager.Users.SingleAsync();
        user.UserName.Should().Be(configureAdmin ? "samh" : "samh2");
        (await userManager.CheckPasswordAsync(user, password)).Should().BeTrue();
        (await userManager.GetRolesAsync(user))
            .Should()
            .Equal(configureAdmin ? IdentityConstant.Role.Admin : IdentityConstant.Role.User);
        await events.Received(1).SendAsync(Arg.Is<UserCreated>(message => message.Id == user.Id));
        events.ReceivedCalls().Should().HaveCount(1);
    }
}

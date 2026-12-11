using System.Linq;
using System.Threading.Tasks;
using System;
using Api;
using BuildingBlocks.Constants;
using BuildingBlocks.TestBase;
using Duende.IdentityServer.Validation;
using FluentAssertions;
using Identity.Configurations;
using Identity.Data.Seed;
using Identity.Data;
using Identity.Identity.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Integration.Test.Identity.Seed;

public class IdentityDataSeederTests : IdentityIntegrationTestBase
{
    public IdentityDataSeederTests(
        TestWriteFixture<Program, IdentityContext> integrationTestFactory) : base(integrationTestFactory)
    {
    }

    [Fact]
    public async Task should_not_create_any_user_when_no_seed_passwords_are_configured()
    {
        // Arrange
        await Fixture.ExecuteDbContextAsync(db => db.Users.ExecuteDeleteAsync());

        // Act
        await RunSeederAsync(Options.Create(new IdentitySeedOptions()));

        // Assert
        var userCount = await Fixture.ExecuteDbContextAsync(db => db.Users.CountAsync());
        userCount.Should().Be(0);
    }

    [Fact]
    public async Task should_create_seed_users_with_configured_passwords()
    {
        // Arrange
        await Fixture.ExecuteDbContextAsync(db => db.Users.ExecuteDeleteAsync());
        var seedOptions = new IdentitySeedOptions
        {
            AdminPassword = Guid.NewGuid().ToString("N"),
            UserPassword = Guid.NewGuid().ToString("N")
        };

        // Act
        await RunSeederAsync(Options.Create(seedOptions));

        // Assert
        using var scope = Fixture.ServiceProvider.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();

        var admin = await userManager.FindByNameAsync(InitialData.Users.First().UserName!);
        admin.Should().NotBeNull();
        (await userManager.CheckPasswordAsync(admin!, seedOptions.AdminPassword)).Should().BeTrue();
        (await userManager.IsInRoleAsync(admin!, IdentityConstant.Role.Admin)).Should().BeTrue();

        var user = await userManager.FindByNameAsync(InitialData.Users.Last().UserName!);
        user.Should().NotBeNull();
        (await userManager.CheckPasswordAsync(user!, seedOptions.UserPassword)).Should().BeTrue();
        (await userManager.IsInRoleAsync(user!, IdentityConstant.Role.User)).Should().BeTrue();
    }

    [Fact]
    public async Task should_create_admin_on_restart_after_its_password_was_rejected()
    {
        // Arrange
        await Fixture.ExecuteDbContextAsync(db => db.Users.ExecuteDeleteAsync());
        var userPassword = Guid.NewGuid().ToString("N");
        await RunSeederAsync(
            Options.Create(new IdentitySeedOptions { AdminPassword = "a", UserPassword = userPassword }));

        var adminPassword = Guid.NewGuid().ToString("N");

        // Act
        await RunSeederAsync(
            Options.Create(new IdentitySeedOptions { AdminPassword = adminPassword, UserPassword = userPassword }));

        // Assert
        using var scope = Fixture.ServiceProvider.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var admin = await userManager.FindByNameAsync(InitialData.Users.First().UserName!);
        admin.Should().NotBeNull();
        (await userManager.CheckPasswordAsync(admin!, adminPassword)).Should().BeTrue();
        (await userManager.IsInRoleAsync(admin!, IdentityConstant.Role.Admin)).Should().BeTrue();
    }

    [Fact]
    public async Task should_reject_password_grant_for_unseeded_admin()
    {
        // Arrange
        await Fixture.ExecuteDbContextAsync(db => db.Users.ExecuteDeleteAsync());
        await RunSeederAsync(Options.Create(new IdentitySeedOptions()));

        using var scope = Fixture.ServiceProvider.CreateScope();
        var validator = ActivatorUtilities.CreateInstance<UserValidator>(scope.ServiceProvider);
        var context = new ResourceOwnerPasswordValidationContext
        {
            UserName = InitialData.Users.First().UserName,
            Password = Guid.NewGuid().ToString("N"),
            Request = new ValidatedTokenRequest()
        };

        // Act
        await validator.ValidateAsync(context);

        // Assert
        context.Result.IsError.Should().BeTrue();
        context.Result.Subject.Should().BeNull();
    }

    private async Task RunSeederAsync(params object[] parameters)
    {
        using var scope = Fixture.ServiceProvider.CreateScope();
        var seeder = ActivatorUtilities.CreateInstance<IdentityDataSeeder>(scope.ServiceProvider, parameters);
        await seeder.SeedAllAsync();
    }
}

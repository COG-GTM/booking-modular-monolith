using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net;
using System.Threading.Tasks;
using System;
using Api;
using BuildingBlocks.Constants;
using BuildingBlocks.TestBase;
using FluentAssertions;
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
        await ClearUsersAsync();

        // Act
        await RunSeederAsync();

        // Assert
        var userCount = await Fixture.ExecuteDbContextAsync(db => db.Users.CountAsync());
        userCount.Should().Be(0);
    }

    [Fact]
    public async Task should_create_seed_users_with_configured_passwords()
    {
        // Arrange
        await ClearUsersAsync();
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
    public async Task should_reject_token_request_for_unseeded_admin()
    {
        // Arrange
        await ClearUsersAsync();
        await RunSeederAsync();

        var request = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["client_id"] = "client",
            ["client_secret"] = "secret",
            ["username"] = InitialData.Users.First().UserName!,
            ["password"] = Guid.NewGuid().ToString("N"),
            ["scope"] = "booking-modular-monolith role"
        });

        // Act
        var response = await Fixture.HttpClient.PostAsync("/connect/token", request);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("access_token");
    }

    private Task ClearUsersAsync() =>
        Fixture.ExecuteDbContextAsync(db => db.Users.ExecuteDeleteAsync());

    private async Task RunSeederAsync(params object[] parameters)
    {
        using var scope = Fixture.ServiceProvider.CreateScope();
        var seeder = ActivatorUtilities.CreateInstance<IdentityDataSeeder>(scope.ServiceProvider, parameters);
        await seeder.SeedAllAsync();
    }
}

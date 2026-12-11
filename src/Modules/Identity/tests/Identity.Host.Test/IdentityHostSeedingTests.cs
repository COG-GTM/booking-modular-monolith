using BuildingBlocks.Constants;
using Identity.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Testcontainers.PostgreSql;
using Xunit;

namespace Identity.Host.Test;

public class IdentityHostSeedingTests
{
    [Fact]
    public async Task ProductionSeedsRolesButNotDemoUsersByDefault()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await using var postgres = new PostgreSqlBuilder()
            .WithImage(Environment.GetEnvironmentVariable("PostgresContainerOptions__ImageName") ?? "postgres:16")
            .WithDatabase("identity_service")
            .WithCommand("-c", "max_prepared_transactions=10")
            .Build();
        await postgres.StartAsync(timeout.Token);

        var directory = Directory.CreateTempSubdirectory("identity-seeding-");
        try
        {
            await using var factory = new ProductionIdentityHost(
                postgres.GetConnectionString(),
                Path.Combine(directory.FullName, "signing.jwk")
            );

            await using var scope = factory.Services.CreateAsyncScope();
            var identity = scope.ServiceProvider.GetRequiredService<IdentityContext>();

            Assert.Empty(await identity.Users.ToListAsync(timeout.Token));
            Assert.Equal(
                new[] { IdentityConstant.Role.Admin, IdentityConstant.Role.User },
                await identity.Roles.OrderBy(role => role.Name).Select(role => role.Name).ToListAsync(timeout.Token)
            );
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class ProductionIdentityHost(string connectionString, string signingKeyPath)
        : WebApplicationFactory<Program>
    {
        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.UseEnvironment(Environments.Production);
            builder.ConfigureHostConfiguration(configuration =>
                configuration.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["PostgresOptions:ConnectionStrings:Identity"] = connectionString,
                        ["AuthOptions:SigningKeyPath"] = signingKeyPath,
                        ["MassTransitOptions:Transport"] = "InMemory",
                        ["Modules:Identity:BackgroundProcessingEnabled"] = "false",
                        ["HealthOptions:Enabled"] = "false",
                        ["ObservabilityOptions:UseOTLPExporter"] = "false",
                    }
                )
            );
            return base.CreateHost(builder);
        }
    }
}

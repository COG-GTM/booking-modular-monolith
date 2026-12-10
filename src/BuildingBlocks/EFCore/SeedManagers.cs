using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.EFCore;

public class SeedManager(ILogger<SeedManager> logger, IWebHostEnvironment env, IServiceProvider serviceProvider)
    : ISeedManager
{
    public async Task ExecuteSeedAsync()
    {
        if (!env.IsEnvironment("test"))
        {
            await using var scope = serviceProvider.CreateAsyncScope();
            var dataSeeders = scope.ServiceProvider.GetServices<IDataSeeder>();

            foreach (var seeder in dataSeeders)
            {
                logger.LogInformation("Seed {SeederName} is started.", seeder.GetType().Name);
                await seeder.SeedAllAsync();
                logger.LogInformation("Seed {SeederName} is completed.", seeder.GetType().Name);
            }
        }
    }

    public async Task ExecuteSeedAsync<TContext>()
        where TContext : DbContext, IDbContext
    {
        if (!env.IsEnvironment("test"))
        {
            await using var scope = serviceProvider.CreateAsyncScope();
            var dataSeeders = scope.ServiceProvider.GetServices<IDataSeeder<TContext>>();

            foreach (var seeder in dataSeeders)
            {
                logger.LogInformation(
                    "Seed {SeederName} for {DbContextName} is started.",
                    seeder.GetType().Name,
                    typeof(TContext).Name
                );
                await seeder.SeedAllAsync();
                logger.LogInformation(
                    "Seed {SeederName} for {DbContextName} is completed.",
                    seeder.GetType().Name,
                    typeof(TContext).Name
                );
            }
        }
    }

    public async Task ExecuteTestSeedAsync()
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var testDataSeeders = scope.ServiceProvider.GetServices<ITestDataSeeder>();

        foreach (var testSeeder in testDataSeeders)
        {
            logger.LogInformation("Seed {SeederName} is started.", testSeeder.GetType().Name);
            await testSeeder.SeedAllAsync();
            logger.LogInformation("Seed {SeederName} is completed.", testSeeder.GetType().Name);
        }
    }
}

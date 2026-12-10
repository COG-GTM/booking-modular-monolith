using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.EFCore
{
    public interface IDataSeeder
    {
        Task SeedAllAsync();
    }

    public interface IDataSeeder<TContext> : IDataSeeder
        where TContext : DbContext, IDbContext { }

    public interface ITestDataSeeder
    {
        Task SeedAllAsync();
    }
}

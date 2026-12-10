using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.EFCore;

public interface ISeedManager
{
    Task ExecuteSeedAsync();
    Task ExecuteSeedAsync<TContext>()
        where TContext : DbContext, IDbContext;
    Task ExecuteTestSeedAsync();
}

using BuildingBlocks.Core.Model;
using BuildingBlocks.EFCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using IsolationLevel = System.Data.IsolationLevel;

namespace BuildingBlocks.PersistMessageProcessor;

public class PersistMessageDbContext : DbContext, IPersistMessageDbContext
{
    private readonly ILogger? _logger;

    public PersistMessageDbContext(
        DbContextOptions<PersistMessageDbContext> options,
        ILogger<PersistMessageDbContext>? logger = null
    )
        : base(options)
    {
        _logger = logger;
    }

    protected PersistMessageDbContext(DbContextOptions options, ILogger? logger = null)
        : base(options)
    {
        _logger = logger;
    }

    public DbSet<PersistMessage> PersistMessage => Set<PersistMessage>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ToSnakeCaseTables();
    }

    //ref: https://learn.microsoft.com/en-us/ef/core/miscellaneous/connection-resiliency#execution-strategies-and-transactions
    public Task ExecuteTransactionalAsync(CancellationToken cancellationToken = default)
    {
        var strategy = Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await Database.BeginTransactionAsync(
                IsolationLevel.ReadCommitted,
                cancellationToken
            );
            try
            {
                await SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                throw;
            }
        });
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        OnBeforeSaving();

        try
        {
            return await base.SaveChangesAsync(cancellationToken);
        }
        //ref: https://learn.microsoft.com/en-us/ef/core/saving/concurrency?tabs=data-annotations#resolving-concurrency-conflicts
        catch (DbUpdateConcurrencyException ex)
        {
            foreach (var entry in ex.Entries)
            {
                var databaseValues = await entry.GetDatabaseValuesAsync(cancellationToken);

                if (databaseValues == null)
                {
                    _logger.LogError(
                        "The record no longer exists in the database, The record has been deleted by another user."
                    );
                    throw;
                }

                // Refresh the original values to bypass next concurrency check
                entry.OriginalValues.SetValues(databaseValues);
            }

            return await base.SaveChangesAsync(cancellationToken);
        }
    }

    public void CreatePersistMessageTableIfNotExists()
    {
        string createTableSql =
            @"
            create table if not exists persist_message (
            id uuid not null,
            data_type text,
            data text,
            created timestamp without time zone not null,
            retry_count integer not null,
            message_status integer not null default 0,
            delivery_type integer not null default 0,
            version bigint not null,
            constraint pk_persist_message primary key (id)
            )";

        Database.ExecuteSqlRaw(createTableSql);
    }

    private void OnBeforeSaving()
    {
        try
        {
            foreach (var entry in ChangeTracker.Entries<IVersion>())
            {
                switch (entry.State)
                {
                    case EntityState.Modified:
                        entry.Entity.Version++;
                        break;

                    case EntityState.Deleted:
                        entry.Entity.Version++;
                        break;
                }
            }
        }
        catch (System.Exception ex)
        {
            throw new System.Exception("try for find IVersion", ex);
        }
    }
}

public class PersistMessageDbContext<TModule>(
    DbContextOptions<PersistMessageDbContext<TModule>> options,
    ILogger<PersistMessageDbContext<TModule>>? logger = null
) : PersistMessageDbContext(options, logger), IPersistMessageDbContext<TModule> { }

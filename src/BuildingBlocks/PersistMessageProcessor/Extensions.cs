using System.Collections.Concurrent;
using BuildingBlocks.Core;
using BuildingBlocks.Web;
using Humanizer;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildingBlocks.PersistMessageProcessor;

public interface IPersistMessageStoreInitializer
{
    string ModuleName { get; }
    string ConnectionString { get; }
    Task InitializeAsync(
        IServiceProvider serviceProvider,
        bool ensureDatabaseCreated = false,
        CancellationToken cancellationToken = default
    );
}

internal sealed class PersistMessageStoreInitializer<TModule>(string moduleName, string connectionString)
    : IPersistMessageStoreInitializer
{
    public string ModuleName { get; } = moduleName;
    public string ConnectionString { get; } = connectionString;

    public async Task InitializeAsync(
        IServiceProvider serviceProvider,
        bool ensureDatabaseCreated = false,
        CancellationToken cancellationToken = default
    )
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PersistMessageDbContext<TModule>>();

        if (ensureDatabaseCreated)
        {
            await dbContext.Database.EnsureCreatedAsync(cancellationToken);
        }

        dbContext.CreatePersistMessageTableIfNotExists();
    }
}

internal sealed class PersistMessageStoreMigration<TModule> : IModuleOutboxMigration<TModule>
{
    public void Apply(IApplicationBuilder app, bool ensureDatabaseCreated = false) =>
        app.UsePersistMessageMigration<TModule>(ensureDatabaseCreated);
}

public static class Extensions
{
    private static readonly ConcurrentDictionary<string, bool> InitializedStores = new();

    public static IServiceCollection AddPersistMessageProcessor(
        this WebApplicationBuilder builder,
        string? connectionName = "persist-message"
    )
    {
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

        builder.Services.AddValidateOptions<PersistMessageOptions>();

        builder.Services.AddDbContext<PersistMessageDbContext>(
            (sp, options) =>
            {
                var aspireConnectionString = builder.Configuration.GetConnectionString(connectionName.Kebaberize());

                var connectionString =
                    aspireConnectionString ?? sp.GetRequiredService<PersistMessageOptions>().ConnectionString;

                ArgumentException.ThrowIfNullOrEmpty(connectionString);

                options
                    .UseNpgsql(
                        connectionString,
                        dbOptions =>
                        {
                            dbOptions.MigrationsAssembly(typeof(PersistMessageDbContext).Assembly.GetName().Name);
                        }
                    )
                    // https://github.com/efcore/EFCore.NamingConventions
                    .UseSnakeCaseNamingConvention();

                options.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
            }
        );

        builder.Services.AddScoped<IPersistMessageDbContext>(provider =>
        {
            var persistMessageDbContext = provider.GetRequiredService<PersistMessageDbContext>();

            persistMessageDbContext.Database.EnsureCreated();
            persistMessageDbContext.CreatePersistMessageTableIfNotExists();

            return persistMessageDbContext;
        });

        builder.Services.AddScoped<IPersistMessageProcessor, PersistMessageProcessor>();
        builder.Services.AddScoped<IEventDelivery, PersistedEventDelivery>();

        builder.Services.AddHostedService<PersistMessageBackgroundService>();

        return builder.Services;
    }

    public static IServiceCollection AddPersistMessageProcessor<TModule>(
        this WebApplicationBuilder builder,
        string moduleName
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleName);

        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

        builder.Services.AddValidateOptions<PersistMessageOptions>();
        builder.Services.AddSingleton(new PersistMessageModuleOptions<TModule>(moduleName));
        builder.Services.TryAddSingleton<IModuleOutboxMigration<TModule>, PersistMessageStoreMigration<TModule>>();

        builder.Services.AddDbContext<PersistMessageDbContext<TModule>>(
            (sp, options) =>
            {
                var connectionString = ResolvePersistMessageConnectionString(builder.Configuration, moduleName);

                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    throw new ArgumentException(
                        $"PersistMessage connection string for module '{moduleName}' not found."
                    );
                }

                options
                    .UseNpgsql(
                        connectionString,
                        dbOptions =>
                        {
                            dbOptions.MigrationsAssembly(
                                typeof(PersistMessageDbContext<TModule>).Assembly.GetName().Name
                            );
                        }
                    )
                    .UseSnakeCaseNamingConvention();

                options.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
            }
        );

        builder.Services.AddSingleton<IPersistMessageStoreInitializer>(sp =>
        {
            var configuration = sp.GetRequiredService<IConfiguration>();
            var connectionString =
                ResolvePersistMessageConnectionString(configuration, moduleName)
                ?? throw new ArgumentException(
                    $"PersistMessage connection string for module '{moduleName}' not found."
                );
            return new PersistMessageStoreInitializer<TModule>(moduleName, connectionString);
        });

        builder.Services.AddScoped<IPersistMessageDbContext<TModule>>(provider =>
        {
            var persistMessageDbContext = provider.GetRequiredService<PersistMessageDbContext<TModule>>();
            var connectionString = persistMessageDbContext.Database.GetConnectionString() ?? moduleName;
            var cacheKey = $"{typeof(TModule).FullName}:{connectionString}";

            if (InitializedStores.TryAdd(cacheKey, true))
            {
                try
                {
                    persistMessageDbContext.CreatePersistMessageTableIfNotExists();
                }
                catch
                {
                    InitializedStores.TryRemove(cacheKey, out _);
                    throw;
                }
            }

            return persistMessageDbContext;
        });

        builder.Services.AddScoped<IPersistMessageProcessor<TModule>, PersistMessageProcessor<TModule>>();
        builder.Services.AddScoped<IEventDelivery<TModule>, PersistedEventDelivery<TModule>>();
        builder.Services.AddHostedService<PersistMessageBackgroundService<TModule>>();

        // Fallback non-generic registrations for single-module standalone hosts
        builder.Services.TryAddScoped<IPersistMessageDbContext>(sp =>
            sp.GetRequiredService<IPersistMessageDbContext<TModule>>()
        );
        builder.Services.TryAddScoped<IPersistMessageProcessor>(sp =>
            sp.GetRequiredService<IPersistMessageProcessor<TModule>>()
        );

        return builder.Services;
    }

    public static IApplicationBuilder UsePersistMessageMigration<TModule>(
        this IApplicationBuilder app,
        bool ensureDatabaseCreated = false
    )
    {
        using var scope = app.ApplicationServices.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<PersistMessageDbContext<TModule>>();

        if (ensureDatabaseCreated)
        {
            dbContext.Database.EnsureCreated();
        }

        dbContext.CreatePersistMessageTableIfNotExists();

        return app;
    }

    public static string? ResolvePersistMessageConnectionString(IConfiguration configuration, string moduleName)
    {
        var aspireModulePersist = configuration.GetConnectionString($"{moduleName.Kebaberize()}-persist-message");
        if (!string.IsNullOrWhiteSpace(aspireModulePersist))
        {
            return aspireModulePersist;
        }

        var aspireModuleDb = configuration.GetConnectionString(moduleName.Kebaberize());
        if (!string.IsNullOrWhiteSpace(aspireModuleDb))
        {
            return aspireModuleDb;
        }

        var perModuleLegacy = configuration[$"PersistMessageOptions:ConnectionString:{moduleName}"];
        if (!string.IsNullOrWhiteSpace(perModuleLegacy))
        {
            return perModuleLegacy;
        }

        var perModulePlural = configuration[$"PersistMessageOptions:ConnectionStrings:{moduleName}"];
        if (!string.IsNullOrWhiteSpace(perModulePlural))
        {
            return perModulePlural;
        }

        // Fall back to the module's own Postgres database (keeps outbox co-located with the service's own DB)
        var modulePostgres = EFCore.Extensions.ResolvePostgresConnectionString(configuration, moduleName);
        if (!string.IsNullOrWhiteSpace(modulePostgres))
        {
            return modulePostgres;
        }

        return configuration.GetConnectionString("persist-message")
            ?? configuration["PersistMessageOptions:ConnectionString"];
    }
}

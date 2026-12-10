using System.Linq.Expressions;
using BuildingBlocks.Core.Model;
using BuildingBlocks.Web;
using Humanizer;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.EFCore;

public static class Extensions
{
    public static IServiceCollection AddCustomDbContext<TContext>(
        this WebApplicationBuilder builder,
        string? connectionName = ""
    )
        where TContext : DbContext, IDbContext
    {
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

        builder.Services.AddValidateOptions<PostgresOptions>();

        builder.Services.AddDbContext<TContext>(
            (sp, options) =>
            {
                var connectionString = ResolvePostgresConnectionString(builder.Configuration, connectionName);

                if (string.IsNullOrEmpty(connectionString))
                {
                    throw new ArgumentException($"Connection string '{connectionName}' not found.");
                }

                var schema = string.IsNullOrWhiteSpace(connectionName)
                    ? null
                    : builder.Configuration[$"PostgresOptions:Schemas:{connectionName}"];

                options
                    .UseNpgsql(
                        connectionString,
                        dbOptions =>
                        {
                            dbOptions.MigrationsAssembly(typeof(TContext).Assembly.GetName().Name);

                            if (!string.IsNullOrWhiteSpace(schema))
                            {
                                dbOptions.MigrationsHistoryTable("__EFMigrationsHistory", schema);
                            }
                        }
                    )
                    .UseSnakeCaseNamingConvention();

                options.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
            }
        );

        builder.Services.AddScoped<ISeedManager, SeedManager>();
        builder.Services.AddScoped<IDbContext>(sp => sp.GetRequiredService<TContext>());

        return builder.Services;
    }

    public static IServiceCollection AddDataSeeder<TContext, TSeeder>(this IServiceCollection services)
        where TContext : DbContext, IDbContext
        where TSeeder : class, IDataSeeder<TContext>
    {
        services.AddScoped<TSeeder>();
        services.AddScoped<IDataSeeder<TContext>>(sp => sp.GetRequiredService<TSeeder>());
        services.AddScoped<IDataSeeder>(sp => sp.GetRequiredService<TSeeder>());

        return services;
    }

    public static string? ResolvePostgresConnectionString(IConfiguration configuration, string? connectionName)
    {
        if (!string.IsNullOrWhiteSpace(connectionName))
        {
            var aspireConnectionString = configuration.GetConnectionString(connectionName.Kebaberize());
            if (!string.IsNullOrWhiteSpace(aspireConnectionString))
            {
                return aspireConnectionString;
            }

            var perServiceLegacy = configuration[$"PostgresOptions:ConnectionString:{connectionName}"];
            if (!string.IsNullOrWhiteSpace(perServiceLegacy))
            {
                return perServiceLegacy;
            }

            var perServicePlural = configuration[$"PostgresOptions:ConnectionStrings:{connectionName}"];
            if (!string.IsNullOrWhiteSpace(perServicePlural))
            {
                return perServicePlural;
            }

            return null;
        }

        return configuration.GetConnectionString("postgres") ?? configuration["PostgresOptions:ConnectionString"];
    }

    public static IApplicationBuilder UseMigration<TContext>(this IApplicationBuilder app)
        where TContext : DbContext, IDbContext
    {
        MigrateAsync<TContext>(app.ApplicationServices).GetAwaiter().GetResult();

        SeedAsync<TContext>(app.ApplicationServices).GetAwaiter().GetResult();

        return app;
    }

    // ref: https://github.com/pdevito3/MessageBusTestingInMemHarness/blob/main/RecipeManagement/src/RecipeManagement/Databases/RecipesDbContext.cs
    public static void FilterSoftDeletedProperties(this ModelBuilder modelBuilder)
    {
        Expression<Func<IAggregate, bool>> filterExpr = e => !e.IsDeleted;

        foreach (
            var mutableEntityType in modelBuilder
                .Model.GetEntityTypes()
                .Where(m => m.ClrType.IsAssignableTo(typeof(IEntity)))
        )
        {
            // modify expression to handle correct child type
            var parameter = Expression.Parameter(mutableEntityType.ClrType);

            var body = ReplacingExpressionVisitor.Replace(filterExpr.Parameters.First(), parameter, filterExpr.Body);

            var lambdaExpression = Expression.Lambda(body, parameter);

            // set filter
            mutableEntityType.SetQueryFilter(lambdaExpression);
        }
    }

    // ref: https://andrewlock.net/customising-asp-net-core-identity-ef-core-naming-conventions-for-postgresql/
    public static void ToSnakeCaseTables(this ModelBuilder modelBuilder)
    {
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
        {
            // Replace table names
            entity.SetTableName(entity.GetTableName()?.Underscore());

            var tableObjectIdentifier = StoreObjectIdentifier.Table(
                entity.GetTableName()?.Underscore()!,
                entity.GetSchema()
            );

            // Replace column names
            foreach (var property in entity.GetProperties())
            {
                property.SetColumnName(property.GetColumnName(tableObjectIdentifier)?.Underscore());
            }

            foreach (var key in entity.GetKeys())
            {
                key.SetName(key.GetName()?.Underscore());
            }

            foreach (var key in entity.GetForeignKeys())
            {
                key.SetConstraintName(key.GetConstraintName()?.Underscore());
            }
        }
    }

    private static async Task MigrateAsync<TContext>(IServiceProvider serviceProvider)
        where TContext : DbContext, IDbContext
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<TContext>>();

        var pendingMigrations = await context.Database.GetPendingMigrationsAsync();

        if (pendingMigrations.Any())
        {
            logger.LogInformation("Applying {Count} pending migrations...", pendingMigrations.Count());

            await context.Database.MigrateAsync();
            logger.LogInformation("Migrations applied successfully.");
        }
    }

    private static async Task SeedAsync<TContext>(IServiceProvider serviceProvider)
        where TContext : DbContext, IDbContext
    {
        await using var scope = serviceProvider.CreateAsyncScope();

        var seedersManager = scope.ServiceProvider.GetRequiredService<ISeedManager>();

        await seedersManager.ExecuteSeedAsync<TContext>();
    }
}

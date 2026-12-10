using Humanizer;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace BuildingBlocks.Mongo
{
    using Web;

    public static class Extensions
    {
        public static IHealthChecksBuilder AddModuleMongoReadiness(
            this IHealthChecksBuilder checks,
            string moduleName,
            string name,
            string service
        )
        {
            checks.Services.AddKeyedSingleton<IMongoDatabase>(
                name,
                (sp, _) =>
                {
                    var options = ResolveMongoOptions(sp.GetRequiredService<IConfiguration>(), moduleName);
                    return new MongoClient(options.ConnectionString).GetDatabase(options.DatabaseName);
                }
            );

            return checks.AddMongoDb(
                sp => sp.GetRequiredKeyedService<IMongoDatabase>(name),
                name: name,
                tags: [service, "ready"],
                timeout: TimeSpan.FromSeconds(2)
            );
        }

        public static IServiceCollection AddMongoDbContext<TContext>(
            this WebApplicationBuilder builder,
            string? moduleName = null,
            Action<MongoOptions>? configurator = null
        )
            where TContext : MongoDbContext
        {
            return builder.Services.AddMongoDbContext<TContext, TContext>(
                builder.Configuration,
                moduleName,
                configurator
            );
        }

        public static IServiceCollection AddMongoDbContext<TContextService, TContextImplementation>(
            this IServiceCollection services,
            IConfiguration configuration,
            string? moduleName = null,
            Action<MongoOptions>? configurator = null
        )
            where TContextService : IMongoDbContext
            where TContextImplementation : MongoDbContext, TContextService
        {
            // Configure root MongoOptions with Aspire-aware defaults
            services
                .AddOptions<MongoOptions>()
                .Bind(configuration.GetSection(nameof(MongoOptions)))
                .PostConfigure(options =>
                {
                    var aspireConnectionString = configuration.GetConnectionString("mongo");
                    options.ConnectionString = aspireConnectionString ?? options.ConnectionString;
                });

            if (configurator is { })
            {
                services.Configure(nameof(MongoOptions), configurator);
            }
            else
            {
                services.AddValidateOptions<MongoOptions>();
            }

            services.AddScoped<TContextImplementation>(sp =>
            {
                var resolvedOptions = ResolveMongoOptions(
                    sp.GetRequiredService<IConfiguration>(),
                    moduleName,
                    configurator
                );

                return ActivatorUtilities.CreateInstance<TContextImplementation>(sp, Options.Create(resolvedOptions));
            });

            if (typeof(TContextService) != typeof(TContextImplementation))
            {
                services.AddScoped(typeof(TContextService), sp => sp.GetRequiredService<TContextImplementation>());
            }

            services.AddScoped<IMongoDbContext>(sp => sp.GetRequiredService<TContextService>());

            services.AddTransient(typeof(IMongoRepository<,>), typeof(MongoRepository<,>));
            services.AddTransient(typeof(IMongoUnitOfWork<>), typeof(MongoUnitOfWork<>));

            return services;
        }

        public static MongoOptions ResolveMongoOptions(
            IConfiguration configuration,
            string? moduleName = null,
            Action<MongoOptions>? configurator = null
        )
        {
            var rootOptions = new MongoOptions();
            configuration.GetSection(nameof(MongoOptions)).Bind(rootOptions);

            var connectionString =
                (
                    !string.IsNullOrWhiteSpace(moduleName)
                        ? configuration.GetConnectionString($"{moduleName.Kebaberize()}-mongo")
                        : null
                )
                ?? configuration.GetConnectionString("mongo")
                ?? (
                    !string.IsNullOrWhiteSpace(moduleName)
                        ? configuration[$"MongoOptions:Services:{moduleName}:ConnectionString"]
                        : null
                )
                ?? rootOptions.ConnectionString;

            var databaseName =
                (
                    !string.IsNullOrWhiteSpace(moduleName)
                        ? configuration[$"MongoOptions:Services:{moduleName}:DatabaseName"]
                        : null
                )
                ?? (
                    !string.IsNullOrWhiteSpace(moduleName)
                        ? $"{moduleName.Underscore()}_read"
                        : rootOptions.DatabaseName
                );

            var resolved = new MongoOptions
            {
                ConnectionString = connectionString,
                DatabaseName = databaseName,
                Services = rootOptions.Services,
            };

            configurator?.Invoke(resolved);

            ArgumentException.ThrowIfNullOrWhiteSpace(resolved.ConnectionString);
            ArgumentException.ThrowIfNullOrWhiteSpace(resolved.DatabaseName);

            return resolved;
        }
    }
}

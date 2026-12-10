using System.Net;
using System.Security.Claims;
using Ardalis.GuardClauses;
using BuildingBlocks.Core.Event;
using BuildingBlocks.Core.Model;
using BuildingBlocks.EFCore;
using BuildingBlocks.Mongo;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.Web;
using Duende.IdentityServer.EntityFramework.Entities;
using EasyNetQ.Management.Client;
using Grpc.Net.Client;
using MassTransit;
using MassTransit.Testing;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;
using NSubstitute;
using Respawn;
using WebMotions.Fake.Authentication.JwtBearer;
using Xunit;
using Xunit.Abstractions;

namespace BuildingBlocks.TestBase;

using System.Globalization;
using Npgsql;
using Testcontainers.EventStoreDb;
using Testcontainers.MongoDb;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

public class TestFixture<TEntryPoint> : IAsyncLifetime
    where TEntryPoint : class
{
    static TestFixture()
    {
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
    }

    private readonly WebApplicationFactory<TEntryPoint> _factory;
    private int Timeout => 120; // Second
    private ITestHarness TestHarness => ServiceProvider?.GetTestHarness();
    private Action<IServiceCollection> TestRegistrationServices { get; set; }
    private PostgreSqlContainer PostgresTestcontainer;
    public RabbitMqContainer RabbitMqTestContainer;
    public MongoDbContainer MongoDbTestContainer;
    public EventStoreDbContainer EventStoreDbTestContainer;
    public CancellationTokenSource CancellationTokenSource;
    private readonly string _mongoSuffix = Guid.NewGuid().ToString("N")[..8];

    public string FlightPostgresConnectionString { get; private set; }
    public string IdentityPostgresConnectionString { get; private set; }
    public string PassengerPostgresConnectionString { get; private set; }
    public string BookingPostgresConnectionString { get; private set; }

    public string FlightMongoDatabaseName => $"flight_read_{_mongoSuffix}";
    public string PassengerMongoDatabaseName => $"passenger_read_{_mongoSuffix}";
    public string BookingMongoDatabaseName => $"booking_read_{_mongoSuffix}";

    public IEnumerable<IPersistMessageBackgroundService> PersistMessageBackgroundServices =>
        ServiceProvider.GetServices<IPersistMessageBackgroundService>();

    public HttpClient HttpClient
    {
        get
        {
            var claims = new Dictionary<string, object>
            {
                { ClaimTypes.Name, "test@sample.com" },
                { ClaimTypes.Role, "admin" },
                { "scope", "flight-api" },
            };

            var httpClient = _factory.CreateClient();
            httpClient.SetFakeBearerToken(claims); // Uses FakeJwtBearer
            return httpClient;
        }
    }

    public GrpcChannel Channel =>
        GrpcChannel.ForAddress(HttpClient.BaseAddress!, new GrpcChannelOptions { HttpClient = HttpClient });

    public IServiceProvider ServiceProvider => _factory?.Services;
    public IConfiguration Configuration => _factory?.Services.GetRequiredService<IConfiguration>();
    public ILogger Logger { get; set; }

    protected TestFixture()
    {
        _factory = new WebApplicationFactory<TEntryPoint>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration(AddCustomAppSettings);

            builder.UseEnvironment("test");

            builder.ConfigureServices(services =>
            {
                TestRegistrationServices?.Invoke(services);
                services.ReplaceSingleton(AddHttpContextAccessorMock);

                var persistBackgroundServices = services
                    .Where(d =>
                        d.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService)
                        && d.ImplementationType is not null
                        && typeof(IPersistMessageBackgroundService).IsAssignableFrom(d.ImplementationType)
                    )
                    .ToList();

                foreach (var descriptor in persistBackgroundServices)
                {
                    services.Remove(descriptor);
                    services.AddSingleton(typeof(IPersistMessageBackgroundService), descriptor.ImplementationType!);
                }

                // Register all ITestDataSeeder implementations dynamically
                services.Scan(scan =>
                    scan.FromApplicationDependencies() // Scan the current app and its dependencies
                        .AddClasses(classes => classes.AssignableTo<ITestDataSeeder>()) // Find classes that implement ITestDataSeeder
                        .AsImplementedInterfaces()
                        .WithScopedLifetime()
                );

                // Add Fake JWT Authentication - we can use SetAdminUser method to set authenticate user to existing HttContextAccessor
                // https://github.com/webmotions/fake-authentication-jwtbearer
                // https://github.com/webmotions/fake-authentication-jwtbearer/issues/14
                services
                    .AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = FakeJwtBearerDefaults.AuthenticationScheme;

                        options.DefaultChallengeScheme = FakeJwtBearerDefaults.AuthenticationScheme;
                    })
                    .AddFakeJwtBearer();

                // Mock Authorization Policies
                services.AddAuthorization(options =>
                {
                    options.AddPolicy(
                        nameof(ApiScope),
                        policy =>
                        {
                            policy.AddAuthenticationSchemes(FakeJwtBearerDefaults.AuthenticationScheme);
                            policy.RequireAuthenticatedUser();
                            policy.RequireClaim("scope", "flight-api"); // Test-specific scope
                        }
                    );
                });
            });
        });
    }

    public async Task InitializeAsync()
    {
        CancellationTokenSource = new CancellationTokenSource();
        await StartTestContainerAsync();
    }

    public async Task DisposeAsync()
    {
        await StopTestContainerAsync();
        await _factory.DisposeAsync();
        await CancellationTokenSource.CancelAsync();
    }

    public virtual void RegisterServices(Action<IServiceCollection> services)
    {
        TestRegistrationServices += services;
    }

    // ref: https://github.com/trbenning/serilog-sinks-xunit
    public ILogger CreateLogger(ITestOutputHelper output)
    {
        if (output == null)
            return null;

        var loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.AddXunit(output);
            builder.SetMinimumLevel(LogLevel.Debug);
        });
        return loggerFactory.CreateLogger("TestLogger");
    }

    protected async Task ExecuteScopeAsync(Func<IServiceProvider, Task> action)
    {
        using var scope = ServiceProvider.CreateScope();
        await action(scope.ServiceProvider);
    }

    protected async Task<T> ExecuteScopeAsync<T>(Func<IServiceProvider, Task<T>> action)
    {
        using var scope = ServiceProvider.CreateScope();

        var result = await action(scope.ServiceProvider);

        return result;
    }

    public Task<TResponse> SendAsync<TResponse>(IRequest<TResponse> request)
    {
        return ExecuteScopeAsync(sp =>
        {
            var mediator = sp.GetRequiredService<IMediator>();

            return mediator.Send(request);
        });
    }

    public Task SendAsync(IRequest request)
    {
        return ExecuteScopeAsync(sp =>
        {
            var mediator = sp.GetRequiredService<IMediator>();
            return mediator.Send(request);
        });
    }

    public async Task Publish<TMessage>(TMessage message, CancellationToken cancellationToken = default)
        where TMessage : class, IEvent
    {
        await TestHarness.Bus.Publish(message, cancellationToken);
    }

    public async Task Publish<TMessage>(TMessage message, Guid messageId, CancellationToken cancellationToken = default)
        where TMessage : class, IEvent
    {
        await TestHarness.Bus.Publish(message, context => context.MessageId = messageId, cancellationToken);
    }

    public ManagementClient CreateRabbitMqManagementClient()
    {
        return new ManagementClient(
            RabbitMqTestContainer?.Hostname,
            TestContainers.RabbitMqContainerConfiguration?.UserName,
            TestContainers.RabbitMqContainerConfiguration?.Password,
            RabbitMqTestContainer?.GetMappedPublicPort(TestContainers.RabbitMqContainerConfiguration.ApiPort)
                ?? TestContainers.RabbitMqContainerConfiguration.ApiPort
        );
    }

    public async Task<bool> WaitForPublishing<TMessage>(CancellationToken cancellationToken = default)
        where TMessage : class, IEvent
    {
        var result = await WaitUntilConditionMet(async () =>
        {
            var published = await TestHarness.Published.Any<TMessage>(cancellationToken);

            return published;
        });

        return result;
    }

    // Ref: https://tech.energyhelpline.com/in-memory-testing-with-masstransit/
    public async Task<bool> WaitUntilConditionMet(Func<Task<bool>> conditionToMet, int? timeoutSecond = null)
    {
        var time = timeoutSecond ?? Timeout;

        var startTime = DateTime.Now;
        var timeoutExpired = false;
        var meet = await conditionToMet.Invoke();

        while (!meet)
        {
            if (timeoutExpired)
            {
                return false;
            }

            await Task.Delay(100);
            meet = await conditionToMet.Invoke();
            timeoutExpired = DateTime.Now - startTime > TimeSpan.FromSeconds(time);
        }

        return true;
    }

    private async Task StartTestContainerAsync()
    {
        PostgresTestcontainer = TestContainers.PostgresTestContainer();
        RabbitMqTestContainer = TestContainers.RabbitMqTestContainer();
        MongoDbTestContainer = TestContainers.MongoTestContainer();
        EventStoreDbTestContainer = TestContainers.EventStoreTestContainer();

        await MongoDbTestContainer.StartAsync();
        await PostgresTestcontainer.StartAsync();
        await ProvisionIsolatedServiceDatabasesAsync();
        await RabbitMqTestContainer.StartAsync();
        await EventStoreDbTestContainer.StartAsync();
    }

    private async Task ProvisionIsolatedServiceDatabasesAsync()
    {
        var adminConnectionString = PostgresTestcontainer.GetConnectionString();

        var services = new (string Role, string Password, string Database)[]
        {
            ("flight_user", "flight_pass", "flight_test"),
            ("identity_user", "identity_pass", "identity_test"),
            ("passenger_user", "passenger_pass", "passenger_test"),
            ("booking_user", "booking_pass", "booking_test"),
        };

        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        foreach (var (role, password, database) in services)
        {
            await using var createRole = new NpgsqlCommand(
                $"CREATE ROLE {role} WITH LOGIN PASSWORD '{password}';",
                conn
            );
            await createRole.ExecuteNonQueryAsync();

            await using var createDb = new NpgsqlCommand($"CREATE DATABASE {database} OWNER {role};", conn);
            await createDb.ExecuteNonQueryAsync();

            await using var revokePublic = new NpgsqlCommand(
                $"REVOKE ALL ON DATABASE {database} FROM PUBLIC; GRANT ALL PRIVILEGES ON DATABASE {database} TO {role};",
                conn
            );
            await revokePublic.ExecuteNonQueryAsync();
        }

        FlightPostgresConnectionString = BuildServiceConnectionString(
            adminConnectionString,
            "flight_test",
            "flight_user",
            "flight_pass"
        );
        IdentityPostgresConnectionString = BuildServiceConnectionString(
            adminConnectionString,
            "identity_test",
            "identity_user",
            "identity_pass"
        );
        PassengerPostgresConnectionString = BuildServiceConnectionString(
            adminConnectionString,
            "passenger_test",
            "passenger_user",
            "passenger_pass"
        );
        BookingPostgresConnectionString = BuildServiceConnectionString(
            adminConnectionString,
            "booking_test",
            "booking_user",
            "booking_pass"
        );
    }

    private static string BuildServiceConnectionString(
        string baseConnectionString,
        string database,
        string username,
        string password
    )
    {
        var builder = new NpgsqlConnectionStringBuilder(baseConnectionString)
        {
            Database = database,
            Username = username,
            Password = password,
            IncludeErrorDetail = true,
        };
        return builder.ConnectionString;
    }

    private async Task StopTestContainerAsync()
    {
        await PostgresTestcontainer.StopAsync();
        await RabbitMqTestContainer.StopAsync();
        await MongoDbTestContainer.StopAsync();
        await EventStoreDbTestContainer.StopAsync();
    }

    private void AddCustomAppSettings(IConfigurationBuilder configuration)
    {
        configuration.AddInMemoryCollection(
            new KeyValuePair<string, string>[]
            {
                new("PostgresOptions:ConnectionStrings:Flight", FlightPostgresConnectionString),
                new("PostgresOptions:ConnectionStrings:Identity", IdentityPostgresConnectionString),
                new("PostgresOptions:ConnectionStrings:Passenger", PassengerPostgresConnectionString),
                new("PersistMessageOptions:Interval", "1"),
                new("PersistMessageOptions:ConnectionStrings:Flight", FlightPostgresConnectionString),
                new("PersistMessageOptions:ConnectionStrings:Identity", IdentityPostgresConnectionString),
                new("PersistMessageOptions:ConnectionStrings:Passenger", PassengerPostgresConnectionString),
                new("PersistMessageOptions:ConnectionStrings:Booking", BookingPostgresConnectionString),
                new("MassTransitOptions:Transport", nameof(BuildingBlocks.MassTransit.TransportType.RabbitMq)),
                new("ConnectionStrings:rabbitmq", RabbitMqTestContainer.GetConnectionString()),
                new("RabbitMqOptions:HostName", RabbitMqTestContainer.Hostname),
                new("RabbitMqOptions:UserName", TestContainers.RabbitMqContainerConfiguration.UserName),
                new("RabbitMqOptions:Password", TestContainers.RabbitMqContainerConfiguration.Password),
                new(
                    "RabbitMqOptions:Port",
                    RabbitMqTestContainer
                        .GetMappedPublicPort(TestContainers.RabbitMqContainerConfiguration.Port)
                        .ToString(NumberFormatInfo.InvariantInfo)
                ),
                new("MongoOptions:ConnectionString", MongoDbTestContainer.GetConnectionString()),
                new("MongoOptions:DatabaseName", TestContainers.MongoContainerConfiguration.Name),
                new("MongoOptions:Services:Flight:ConnectionString", MongoDbTestContainer.GetConnectionString()),
                new("MongoOptions:Services:Flight:DatabaseName", FlightMongoDatabaseName),
                new("MongoOptions:Services:Passenger:ConnectionString", MongoDbTestContainer.GetConnectionString()),
                new("MongoOptions:Services:Passenger:DatabaseName", PassengerMongoDatabaseName),
                new("MongoOptions:Services:Booking:ConnectionString", MongoDbTestContainer.GetConnectionString()),
                new("MongoOptions:Services:Booking:DatabaseName", BookingMongoDatabaseName),
                new("EventStoreOptions:ConnectionString", EventStoreDbTestContainer.GetConnectionString()),
            }
        );
    }

    private IHttpContextAccessor AddHttpContextAccessorMock(IServiceProvider serviceProvider)
    {
        var httpContextAccessorMock = Substitute.For<IHttpContextAccessor>();
        using var scope = serviceProvider.CreateScope();

        httpContextAccessorMock.HttpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };

        httpContextAccessorMock.HttpContext.Request.Host = new HostString("localhost", 6012);
        httpContextAccessorMock.HttpContext.Request.Scheme = "http";

        return httpContextAccessorMock;
    }
}

public class TestWriteFixture<TEntryPoint, TWContext> : TestFixture<TEntryPoint>
    where TEntryPoint : class
    where TWContext : DbContext
{
    public Task ExecuteDbContextAsync(Func<TWContext, Task> action)
    {
        return ExecuteScopeAsync(sp => action(sp.GetService<TWContext>()));
    }

    public Task ExecuteDbContextAsync(Func<TWContext, ValueTask> action)
    {
        return ExecuteScopeAsync(sp => action(sp.GetService<TWContext>()).AsTask());
    }

    public Task ExecuteDbContextAsync(Func<TWContext, IMediator, Task> action)
    {
        return ExecuteScopeAsync(sp => action(sp.GetService<TWContext>(), sp.GetService<IMediator>()));
    }

    public Task<T> ExecuteDbContextAsync<T>(Func<TWContext, Task<T>> action)
    {
        return ExecuteScopeAsync(sp => action(sp.GetService<TWContext>()));
    }

    public Task<T> ExecuteDbContextAsync<T>(Func<TWContext, ValueTask<T>> action)
    {
        return ExecuteScopeAsync(sp => action(sp.GetService<TWContext>()).AsTask());
    }

    public Task<T> ExecuteDbContextAsync<T>(Func<TWContext, IMediator, Task<T>> action)
    {
        return ExecuteScopeAsync(sp => action(sp.GetService<TWContext>(), sp.GetService<IMediator>()));
    }

    public Task InsertAsync<T>(params T[] entities)
        where T : class
    {
        return ExecuteDbContextAsync(db =>
        {
            foreach (var entity in entities)
            {
                db.Set<T>().Add(entity);
            }

            return db.SaveChangesAsync();
        });
    }

    public async Task InsertAsync<TEntity>(TEntity entity)
        where TEntity : class
    {
        await ExecuteDbContextAsync(db =>
        {
            db.Set<TEntity>().Add(entity);

            return db.SaveChangesAsync();
        });
    }

    public Task InsertAsync<TEntity, TEntity2>(TEntity entity, TEntity2 entity2)
        where TEntity : class
        where TEntity2 : class
    {
        return ExecuteDbContextAsync(db =>
        {
            db.Set<TEntity>().Add(entity);
            db.Set<TEntity2>().Add(entity2);

            return db.SaveChangesAsync();
        });
    }

    public Task InsertAsync<TEntity, TEntity2, TEntity3>(TEntity entity, TEntity2 entity2, TEntity3 entity3)
        where TEntity : class
        where TEntity2 : class
        where TEntity3 : class
    {
        return ExecuteDbContextAsync(db =>
        {
            db.Set<TEntity>().Add(entity);
            db.Set<TEntity2>().Add(entity2);
            db.Set<TEntity3>().Add(entity3);

            return db.SaveChangesAsync();
        });
    }

    public Task InsertAsync<TEntity, TEntity2, TEntity3, TEntity4>(
        TEntity entity,
        TEntity2 entity2,
        TEntity3 entity3,
        TEntity4 entity4
    )
        where TEntity : class
        where TEntity2 : class
        where TEntity3 : class
        where TEntity4 : class
    {
        return ExecuteDbContextAsync(db =>
        {
            db.Set<TEntity>().Add(entity);
            db.Set<TEntity2>().Add(entity2);
            db.Set<TEntity3>().Add(entity3);
            db.Set<TEntity4>().Add(entity4);

            return db.SaveChangesAsync();
        });
    }

    public Task<T> FindAsync<T, TKey>(TKey id)
        where T : class, IEntity
    {
        return ExecuteDbContextAsync(db => db.Set<T>().FindAsync(id).AsTask());
    }

    public Task<T> FirstOrDefaultAsync<T>()
        where T : class, IEntity
    {
        return ExecuteDbContextAsync(db => db.Set<T>().FirstOrDefaultAsync());
    }
}

public class TestReadFixture<TEntryPoint, TRContext> : TestFixture<TEntryPoint>
    where TEntryPoint : class
    where TRContext : MongoDbContext
{
    public Task ExecuteReadContextAsync(Func<TRContext, Task> action)
    {
        return ExecuteScopeAsync(sp => action(sp.GetRequiredService<TRContext>()));
    }

    public Task<T> ExecuteReadContextAsync<T>(Func<TRContext, Task<T>> action)
    {
        return ExecuteScopeAsync(sp => action(sp.GetRequiredService<TRContext>()));
    }

    public async Task InsertMongoDbContextAsync<T>(string collectionName, params T[] entities)
        where T : class
    {
        await ExecuteReadContextAsync(async db =>
        {
            await db.GetCollection<T>(collectionName).InsertManyAsync(entities.ToList());
        });
    }
}

public class TestFixture<TEntryPoint, TWContext, TRContext> : TestWriteFixture<TEntryPoint, TWContext>
    where TEntryPoint : class
    where TWContext : DbContext
    where TRContext : MongoDbContext
{
    public Task ExecuteReadContextAsync(Func<TRContext, Task> action)
    {
        return ExecuteScopeAsync(sp => action(sp.GetRequiredService<TRContext>()));
    }

    public Task<T> ExecuteReadContextAsync<T>(Func<TRContext, Task<T>> action)
    {
        return ExecuteScopeAsync(sp => action(sp.GetRequiredService<TRContext>()));
    }

    public async Task InsertMongoDbContextAsync<T>(string collectionName, params T[] entities)
        where T : class
    {
        await ExecuteReadContextAsync(async db =>
        {
            await db.GetCollection<T>(collectionName).InsertManyAsync(entities.ToList());
        });
    }
}

public class TestFixtureCore<TEntryPoint> : IAsyncLifetime
    where TEntryPoint : class
{
    private readonly List<(NpgsqlConnection Connection, Respawner Respawner)> _respawners = new();
    private Type _dbContextType;

    public TestFixtureCore(
        TestFixture<TEntryPoint> integrationTestFixture,
        ITestOutputHelper outputHelper,
        Type dbContextType = null
    )
    {
        Fixture = integrationTestFixture;
        integrationTestFixture.RegisterServices(RegisterTestsServices);
        integrationTestFixture.Logger = integrationTestFixture.CreateLogger(outputHelper);
        _dbContextType = dbContextType;
    }

    public TestFixture<TEntryPoint> Fixture { get; }

    public async Task InitializeAsync()
    {
        await InitPostgresAsync();
    }

    public async Task DisposeAsync()
    {
        await ResetPostgresAsync();
        await ResetMongoAsync();
        await ResetRabbitMqAsync();
    }

    private async Task InitPostgresAsync()
    {
        var trackedConnections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (_dbContextType != null)
        {
            using var scope = Fixture.ServiceProvider.CreateScope();

            if (scope.ServiceProvider.GetRequiredService(_dbContextType) is DbContext dbContext)
            {
                await dbContext.Database.EnsureCreatedAsync();
                var connString = dbContext.Database.GetConnectionString();
                if (!string.IsNullOrWhiteSpace(connString))
                {
                    trackedConnections.Add(connString);
                }
            }
        }

        var initializers = Fixture.ServiceProvider.GetServices<IPersistMessageStoreInitializer>().ToList();
        foreach (var initializer in initializers)
        {
            await initializer.InitializeAsync(Fixture.ServiceProvider, ensureDatabaseCreated: false);
            if (!string.IsNullOrWhiteSpace(initializer.ConnectionString))
            {
                trackedConnections.Add(initializer.ConnectionString);
            }
        }

        foreach (var connectionString in trackedConnections)
        {
            var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();

            var respawner = await Respawner.CreateAsync(
                connection,
                new RespawnerOptions { DbAdapter = DbAdapter.Postgres, TablesToIgnore = ["__EFMigrationsHistory"] }
            );
            _respawners.Add((connection, respawner));
        }

        foreach (var bgService in Fixture.PersistMessageBackgroundServices)
        {
            await bgService.StartAsync(Fixture.CancellationTokenSource.Token);
        }

        if (_dbContextType != null)
        {
            await SeedDataAsync();
        }
    }

    private async Task ResetPostgresAsync()
    {
        foreach (var bgService in Fixture.PersistMessageBackgroundServices)
        {
            await bgService.StopAsync(Fixture.CancellationTokenSource.Token);
        }

        foreach (var (connection, respawner) in _respawners)
        {
            await respawner.ResetAsync(connection);
            await connection.DisposeAsync();
        }

        _respawners.Clear();
    }

    private async Task ResetMongoAsync(CancellationToken cancellationToken = default)
    {
        //https://stackoverflow.com/questions/3366397/delete-everything-in-a-mongodb-database
        var dbClient = new MongoClient(Fixture.MongoDbTestContainer?.GetConnectionString());

        var databaseNames = new[]
        {
            TestContainers.MongoContainerConfiguration.Name,
            Fixture.FlightMongoDatabaseName,
            Fixture.PassengerMongoDatabaseName,
            Fixture.BookingMongoDatabaseName,
        };

        foreach (var dbName in databaseNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var database = dbClient.GetDatabase(dbName);
            var collections = await database.ListCollectionsAsync(cancellationToken: cancellationToken);

            foreach (var collection in collections.ToList())
            {
                await database.DropCollectionAsync(collection["name"].AsString, cancellationToken);
            }
        }
    }

    // Purge queued messages between tests but keep the topology: the bus stays connected for the whole fixture,
    // so removing bindings would stop consumers from receiving in later tests.
    private async Task ResetRabbitMqAsync(CancellationToken cancellationToken = default)
    {
        using var managementClient = Fixture.CreateRabbitMqManagementClient();

        var queues = await managementClient.GetQueuesAsync(cancellationToken: cancellationToken);

        foreach (var queue in queues)
        {
            await managementClient.PurgeAsync(queue, cancellationToken);
        }
    }

    protected virtual void RegisterTestsServices(IServiceCollection services) { }

    private async Task SeedDataAsync()
    {
        using var scope = Fixture.ServiceProvider.CreateScope();

        var seedManager = scope.ServiceProvider.GetService<ISeedManager>();
        await seedManager.ExecuteTestSeedAsync();
    }
}

public abstract class TestReadBase<TEntryPoint, TRContext> : TestFixtureCore<TEntryPoint>
    // ,IClassFixture<IntegrationTestFactory<TEntryPoint, TWContext>>
    where TEntryPoint : class
    where TRContext : MongoDbContext
{
    protected TestReadBase(
        TestReadFixture<TEntryPoint, TRContext> integrationTestFixture,
        ITestOutputHelper outputHelper = null
    )
        : base(integrationTestFixture, outputHelper)
    {
        Fixture = integrationTestFixture;
    }

    public TestReadFixture<TEntryPoint, TRContext> Fixture { get; }
}

public abstract class TestWriteBase<TEntryPoint, TWContext> : TestFixtureCore<TEntryPoint>
    //,IClassFixture<IntegrationTestFactory<TEntryPoint, TWContext>>
    where TEntryPoint : class
    where TWContext : DbContext
{
    protected TestWriteBase(
        TestWriteFixture<TEntryPoint, TWContext> integrationTestFixture,
        ITestOutputHelper outputHelper = null
    )
        : base(integrationTestFixture, outputHelper, typeof(TWContext))
    {
        Fixture = integrationTestFixture;
    }

    public TestWriteFixture<TEntryPoint, TWContext> Fixture { get; }
}

public abstract class TestBase<TEntryPoint, TWContext, TRContext> : TestFixtureCore<TEntryPoint>
    //,IClassFixture<IntegrationTestFactory<TEntryPoint, TWContext, TRContext>>
    where TEntryPoint : class
    where TWContext : DbContext
    where TRContext : MongoDbContext
{
    protected TestBase(
        TestFixture<TEntryPoint, TWContext, TRContext> integrationTestFixture,
        ITestOutputHelper outputHelper = null
    )
        : base(integrationTestFixture, outputHelper, typeof(TWContext))
    {
        Fixture = integrationTestFixture;
    }

    public TestFixture<TEntryPoint, TWContext, TRContext> Fixture { get; }
}

using Booking;
using BuildingBlocks.Exception;
using BuildingBlocks.Jwt;
using BuildingBlocks.MassTransit;
using BuildingBlocks.Mongo;
using BuildingBlocks.OpenApi;
using BuildingBlocks.ProblemDetails;
using BuildingBlocks.Web;
using Figgle.Fonts;
using Flight;
using Grpc.AspNetCore.HealthChecks;
using Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Passenger;
using PersistMessageExtensions = BuildingBlocks.PersistMessageProcessor.Extensions;
using PostgresExtensions = BuildingBlocks.EFCore.Extensions;

namespace Api.Extensions;

public static class SharedInfrastructureExtensions
{
    public static bool IsModuleEnabled(this IConfiguration configuration, string moduleName) =>
        configuration.GetValue($"Modules:{moduleName}:Enabled", true);

    public static WebApplicationBuilder AddSharedInfrastructure(this WebApplicationBuilder builder)
    {
        var appOptions = builder.Services.GetOptions<AppOptions>(nameof(AppOptions));
        Console.WriteLine(FiggleFonts.Standard.Render(appOptions.Name));

        builder.AddServiceDefaults();
        AddMonolithPostgresReadiness(builder);
        if (builder.Configuration.IsModuleEnabled(nameof(Booking)))
            builder
                .Services.AddHealthChecks()
                .AddModuleMongoReadiness(nameof(Booking), "booking-mongo", "booking-ready");

        builder.Services.AddJwt();
        builder.Services.AddScoped<ICurrentUserProvider, CurrentUserProvider>();
        builder.Services.AddTransient<AuthHeaderHandler>();

        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddControllers();
        builder.Services.AddAspnetOpenApi();
        builder.Services.AddCustomVersioning();
        builder.Services.AddHttpContextAccessor();

        var messagingModules = new List<MessagingModule>();
        if (builder.Configuration.IsModuleEnabled("Identity"))
            messagingModules.Add(MessagingModule.For<IdentityRoot>("Identity"));
        if (builder.Configuration.IsModuleEnabled("Flight"))
            messagingModules.Add(MessagingModule.For<FlightRoot>("Flight"));
        if (builder.Configuration.IsModuleEnabled("Passenger"))
            messagingModules.Add(MessagingModule.For<PassengerRoot>("Passenger"));
        if (builder.Configuration.IsModuleEnabled("Booking"))
            messagingModules.Add(MessagingModule.For<BookingRoot>("Booking"));

        builder.Services.AddCustomMassTransit(
            builder.Environment,
            builder.Configuration,
            typeof(ConsumeFilter<>),
            [.. messagingModules]
        );

        builder.Services.Configure<ApiBehaviorOptions>(options => options.SuppressModelStateInvalidFilter = true);

        builder.Services.AddGrpc(options =>
        {
            options.Interceptors.Add<GrpcExceptionInterceptor>();
        });
        builder.Services.AddGrpcHealthChecks();
        builder.Services.PostConfigure<GrpcHealthChecksOptions>(options =>
            options.Services.Map(string.Empty, check => !check.Tags.Contains("booking-ready"))
        );

        builder.Services.AddEasyCaching(options =>
        {
            options.UseInMemory(builder.Configuration, "mem");
        });
        builder.Services.AddProblemDetails();

        return builder;
    }

    private static void AddMonolithPostgresReadiness(WebApplicationBuilder builder)
    {
        var checks = builder.Services.AddHealthChecks();
        AddPostgresCheck(
            nameof(Identity),
            "identity-postgres",
            config => PostgresExtensions.ResolvePostgresConnectionString(config, nameof(Identity)),
            ["ready"]
        );
        AddPostgresCheck(
            nameof(Passenger),
            "passenger-postgres",
            config => PostgresExtensions.ResolvePostgresConnectionString(config, nameof(Passenger)),
            ["ready"]
        );
        AddPostgresCheck(
            nameof(Booking),
            "booking-outbox",
            config => PersistMessageExtensions.ResolvePersistMessageConnectionString(config, nameof(Booking)),
            ["booking-ready", "ready"]
        );

        void AddPostgresCheck(string moduleName, string name, Func<IConfiguration, string?> resolve, string[] tags)
        {
            if (
                builder.Configuration.IsModuleEnabled(moduleName)
                && !string.IsNullOrWhiteSpace(resolve(builder.Configuration))
            )
                checks.AddNpgSql(
                    provider =>
                        resolve(provider.GetRequiredService<IConfiguration>())
                        ?? throw new InvalidOperationException($"The connection string for {name} is required."),
                    name: name,
                    tags: tags,
                    timeout: TimeSpan.FromSeconds(2)
                );
        }
    }

    public static WebApplication UserSharedInfrastructure(this WebApplication app, bool mapReadiness = false)
    {
        var appOptions = app.Configuration.GetOptions<AppOptions>(nameof(AppOptions));

        app.UseServiceDefaults(mapReadiness: mapReadiness);

        app.UseCustomProblemDetails(error =>
            error is DbUpdateConcurrencyException ? StatusCodes.Status409Conflict : null
        );

        app.UseCorrelationId();

        app.MapGet("/", x => x.Response.WriteAsync(appOptions.Name));

        if (app.Environment.IsDevelopment())
        {
            app.UseAspnetOpenApi();
        }

        return app;
    }
}

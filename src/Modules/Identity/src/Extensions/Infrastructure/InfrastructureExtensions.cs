using BuildingBlocks.Core;
using BuildingBlocks.EFCore;
using BuildingBlocks.Mapster;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.Web;
using FluentValidation;
using Identity.Data;
using Identity.Data.Seed;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;

namespace Identity.Extensions.Infrastructure;

public static class InfrastructureExtensions
{
    public static WebApplicationBuilder AddIdentityModules(this WebApplicationBuilder builder)
    {
        builder.AddMinimalEndpoints(assemblies: typeof(IdentityRoot).Assembly);
        builder.Services.AddValidatorsFromAssembly(typeof(IdentityRoot).Assembly);
        builder.Services.AddCustomMapster(typeof(IdentityRoot).Assembly);
        builder.AddCustomDbContext<IdentityContext>(nameof(Identity));
        builder.AddPersistMessageProcessor<IdentityRoot>(nameof(Identity));
        builder.Services.AddModuleEventDispatcher<IdentityRoot, IdentityEventMapper>();
        builder.Services.AddDataSeeder<IdentityContext, IdentityDataSeeder>();
        builder.AddCustomIdentityServer();

        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        });

        builder.Services.AddCustomMediatR();

        return builder;
    }

    public static WebApplication UseIdentityModules(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.UseIdentityServer();
        app.UseMigration<IdentityContext>();
        app.UsePersistMessageMigration<IdentityRoot>();

        return app;
    }
}

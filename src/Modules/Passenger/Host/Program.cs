using BuildingBlocks.Exception;
using BuildingBlocks.Jwt;
using BuildingBlocks.MassTransit;
using BuildingBlocks.OpenApi;
using BuildingBlocks.ProblemDetails;
using BuildingBlocks.Web;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Passenger;
using Passenger.Extensions.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddPassengerModules();

var postgres = BuildingBlocks.EFCore.Extensions.ResolvePostgresConnectionString(
    builder.Configuration,
    nameof(Passenger)
);
ArgumentException.ThrowIfNullOrWhiteSpace(postgres);
builder.Services.AddHealthChecks().AddNpgSql(postgres, name: "passenger-postgres", tags: ["ready"]);

builder.Services.Configure<AppOptions>(builder.Configuration.GetSection(nameof(AppOptions)));
builder.Services.AddJwt();
builder.Services.AddScoped<ICurrentUserProvider, CurrentUserProvider>();
builder.Services.AddHttpEventDispatching();
builder.Services.AddCustomVersioning();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddAspnetOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddEasyCaching(options => options.UseInMemory(builder.Configuration, "mem"));

builder.Services.AddGrpc(options => options.Interceptors.Add<GrpcExceptionInterceptor>());
builder.Services.AddCustomMassTransit(
    builder.Environment,
    builder.Configuration,
    typeof(ConsumeFilter<>),
    MessagingModule.For<PassengerRoot>(nameof(Passenger))
);

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();
app.UseServiceDefaults();
app.UseCustomProblemDetails(error => error is DbUpdateConcurrencyException ? StatusCodes.Status409Conflict : null);
app.UseCorrelationId();

if (app.Environment.IsDevelopment())
{
    app.UseAspnetOpenApi();
}
else
{
    app.MapHealthChecks("/health");
    app.MapHealthChecks("/alive", new HealthCheckOptions { Predicate = check => check.Tags.Contains("live") });
}

app.MapHealthChecks("/health/ready");
app.UsePassengerModules();
app.MapGrpcHealthChecksService();
app.MapMinimalEndpoints();

app.Run();

namespace Passenger.Host
{
    public partial class Program { }
}

using BuildingBlocks.Jwt;
using BuildingBlocks.MassTransit;
using BuildingBlocks.PersistMessageProcessor;
using BuildingBlocks.ProblemDetails;
using BuildingBlocks.Web;
using Identity;
using Identity.Extensions.Infrastructure;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.Services.AddJwt();
builder.Services.AddCustomVersioning();
builder.Services.AddEasyCaching(options => options.UseInMemory(builder.Configuration, "mem"));
builder.Services.AddProblemDetails();
builder.Services.AddCustomMassTransit(
    builder.Environment,
    builder.Configuration,
    typeof(ConsumeFilter<>),
    MessagingModule.For<IdentityRoot>("Identity")
);
builder.AddIdentityModules();
builder.Services.AddHttpEventDispatching();

var app = builder.Build();

app.UseCustomProblemDetails(error => error is DbUpdateConcurrencyException ? StatusCodes.Status409Conflict : null);
app.UseCorrelationId();
app.UseIdentityModules();
app.UseAuthentication();
app.UseAuthorization();
app.UseServiceDefaults(includeReadinessInLegacyHealth: !app.Environment.IsDevelopment());

app.MapMinimalEndpoints();

app.Run();

namespace Identity.Host
{
    public partial class Program { }
}

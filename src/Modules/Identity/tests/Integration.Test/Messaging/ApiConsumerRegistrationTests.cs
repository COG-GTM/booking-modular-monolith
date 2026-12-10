using System.Collections.Generic;
using System.Linq;
using Api.Extensions;
using FluentAssertions;
using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Passenger.Identity.Consumers.RegisteringNewUser.V1;
using Xunit;

namespace Integration.Test.Messaging;

public class ApiConsumerRegistrationTests
{
    [Fact]
    public void should_register_module_consumers_in_the_api_host()
    {
        var services = BuildApiServices();

        services.Any(service => service.ServiceType == typeof(RegisterNewUserHandler)).Should().BeTrue();
    }

    [Fact]
    public void should_not_register_consumers_from_non_module_assemblies_loaded_in_the_app_domain()
    {
        typeof(ApiRegistrationProbeConsumer).Assembly.GetName().Name.Should().Be("Integration.Test");

        var services = BuildApiServices();

        services.Any(service => service.ServiceType == typeof(ApiRegistrationProbeConsumer)).Should().BeFalse();
    }

    [Fact]
    public void should_skip_consumers_of_a_module_with_background_processing_disabled()
    {
        var services = BuildApiServices(
            new Dictionary<string, string?> { ["Modules:Passenger:BackgroundProcessingEnabled"] = "false" }
        );

        services.Any(service => service.ServiceType == typeof(RegisterNewUserHandler)).Should().BeFalse();
    }

    private static IServiceCollection BuildApiServices(IDictionary<string, string?>? overrides = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "test" });
        var settings = new Dictionary<string, string?>
        {
            ["AppOptions:Name"] = "Booking-Modular-Monolith",
            ["Jwt:Authority"] = "https://localhost:3000",
            ["Jwt:Audience"] = "booking-modular-monolith",
        };
        foreach (var (key, value) in overrides ?? new Dictionary<string, string?>())
            settings[key] = value;
        builder.Configuration.AddInMemoryCollection(settings);

        builder.AddSharedInfrastructure();

        return builder.Services;
    }
}

public sealed record ApiRegistrationProbeEvent;

public sealed class ApiRegistrationProbeConsumer : IConsumer<ApiRegistrationProbeEvent>
{
    public System.Threading.Tasks.Task Consume(ConsumeContext<ApiRegistrationProbeEvent> context) =>
        System.Threading.Tasks.Task.CompletedTask;
}

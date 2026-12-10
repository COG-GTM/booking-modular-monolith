using Booking.Configuration;
using Booking.Extensions.Infrastructure;
using Flight;
using Grpc.Core;
using Grpc.Net.Client;
using Grpc.Net.ClientFactory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Passenger;
using Xunit;

namespace Integration.Test.Booking.Features;

public class GrpcClientConfigurationTests
{
    [Theory]
    [InlineData("Grpc:FlightAddress", "")]
    [InlineData("Grpc:FlightAddress", "/flight")]
    [InlineData("Grpc:FlightAddress", "ftp://flight")]
    [InlineData("Grpc:PassengerAddress", "http://passenger/rpc")]
    [InlineData("Grpc:Deadline", "00:00:00")]
    [InlineData("Grpc:HealthDeadline", "-00:00:01")]
    public void Booking_rejects_invalid_upstream_configuration(string key, string value)
    {
        using var provider = BuildProvider(new KeyValuePair<string, string?>(key, value));

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<GrpcOptions>>().Value);
    }

    [Fact]
    public void Booking_retries_only_read_methods_on_unavailable_with_at_most_three_attempts()
    {
        using var provider = BuildProvider();
        var flightService = FlightReflection.Descriptor.Services[0].FullName;
        var passengerService = PassengerReflection.Descriptor.Services[0].FullName;

        AssertReadRetryPolicy(provider, flightService, ["GetById", "GetAvailableSeats"]);
        AssertReadRetryPolicy(provider, passengerService, ["GetById"]);
    }

    private static void AssertReadRetryPolicy(IServiceProvider provider, string service, string[] methods)
    {
        var registration = provider.GetRequiredService<IOptionsMonitor<GrpcClientFactoryOptions>>().Get(service);
        var channel = new GrpcChannelOptions();
        foreach (var configure in registration.ChannelOptionsActions)
        {
            configure(channel);
        }

        var policy = Assert.Single(channel.ServiceConfig!.MethodConfigs);
        Assert.All(policy.Names, name => Assert.Equal(service, name.Service));
        Assert.Equal(methods.Order(), policy.Names.Select(name => name.Method).Order());
        var retry = Assert.IsType<Grpc.Net.Client.Configuration.RetryPolicy>(policy.RetryPolicy);
        Assert.Equal(3, retry.MaxAttempts);
        Assert.Equal(StatusCode.Unavailable, Assert.Single(retry.RetryableStatusCodes));
    }

    private static ServiceProvider BuildProvider(params KeyValuePair<string, string?>[] overrides)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["Grpc:FlightAddress"] = "http://flight",
                    ["Grpc:PassengerAddress"] = "https://passenger",
                }
            )
            .AddInMemoryCollection(overrides)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddGrpcClients();
        return services.BuildServiceProvider();
    }
}

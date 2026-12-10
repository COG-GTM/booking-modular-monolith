using Booking.Configuration;
using Flight;
using Grpc.Core;
using Grpc.Health.V1;
using Grpc.Net.Client.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Passenger;

namespace Booking.Extensions.Infrastructure;

public static class GrpcClientExtensions
{
    public static IServiceCollection AddGrpcClients(this IServiceCollection services)
    {
        services.AddServiceDiscovery();
        services
            .AddOptions<GrpcOptions>()
            .BindConfiguration("Grpc")
            .Validate(
                options => IsEndpoint(options.FlightAddress) && IsEndpoint(options.PassengerAddress),
                "Grpc:FlightAddress and Grpc:PassengerAddress must be absolute HTTP or HTTPS endpoints."
            )
            .Validate(
                options => options.Deadline > TimeSpan.Zero && options.HealthDeadline > TimeSpan.Zero,
                "gRPC deadlines must be positive."
            )
            .ValidateOnStart();
        services.AddSingleton<GrpcDeadlineInterceptor>();

        var flightService = FlightReflection.Descriptor.Services[0];
        var passengerService = PassengerReflection.Descriptor.Services[0];

        AddClient<FlightGrpcService.FlightGrpcServiceClient>(
                services,
                flightService.FullName,
                options => options.FlightAddress
            )
            .AddInterceptor<GrpcDeadlineInterceptor>()
            .ConfigureChannel(channel =>
                channel.ServiceConfig = RetryReads(
                    new MethodName { Service = flightService.FullName, Method = "GetById" },
                    new MethodName { Service = flightService.FullName, Method = "GetAvailableSeats" }
                )
            );

        AddClient<PassengerGrpcService.PassengerGrpcServiceClient>(
                services,
                passengerService.FullName,
                options => options.PassengerAddress
            )
            .AddInterceptor<GrpcDeadlineInterceptor>()
            .ConfigureChannel(channel =>
                channel.ServiceConfig = RetryReads(
                    new MethodName { Service = passengerService.FullName, Method = "GetById" }
                )
            );

        AddClient<Health.HealthClient>(
            services,
            GrpcUpstreamHealthCheck.FlightClientName,
            options => options.FlightAddress
        );
        AddClient<Health.HealthClient>(
            services,
            GrpcUpstreamHealthCheck.PassengerClientName,
            options => options.PassengerAddress
        );

        services
            .AddHealthChecks()
            .AddCheck<GrpcUpstreamHealthCheck>("booking-grpc-upstreams", tags: ["booking-ready", "ready"]);

        return services;
    }

    private static bool IsEndpoint(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https"
        && uri.Host.Length > 0
        && uri.UserInfo.Length == 0
        && uri.PathAndQuery == "/"
        && uri.Fragment.Length == 0;

#pragma warning disable EXTEXP0001
    private static IHttpClientBuilder AddClient<T>(
        IServiceCollection services,
        string name,
        Func<GrpcOptions, string> address
    )
        where T : class =>
        services
            .AddGrpcClient<T>(
                name,
                (sp, options) =>
                {
                    options.Address = new Uri(address(sp.GetRequiredService<IOptions<GrpcOptions>>().Value));
                }
            )
            .RemoveAllResilienceHandlers()
            .AddServiceDiscovery();
#pragma warning restore EXTEXP0001

    private static ServiceConfig RetryReads(params MethodName[] methods)
    {
        var config = new MethodConfig
        {
            RetryPolicy = new RetryPolicy
            {
                MaxAttempts = 3,
                InitialBackoff = TimeSpan.FromMilliseconds(100),
                MaxBackoff = TimeSpan.FromMilliseconds(500),
                BackoffMultiplier = 2,
                RetryableStatusCodes = { StatusCode.Unavailable },
            },
        };

        foreach (var method in methods)
        {
            config.Names.Add(method);
        }

        return new ServiceConfig { MethodConfigs = { config } };
    }
}

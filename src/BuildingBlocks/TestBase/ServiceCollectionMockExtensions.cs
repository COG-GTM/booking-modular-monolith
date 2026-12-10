using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace BuildingBlocks.Web;

public static class ServiceCollectionMockExtensions
{
    public static IServiceCollection ReplaceServiceWithSingletonMock<TService>(this IServiceCollection services)
        where TService : class
    {
        services.ReplaceSingleton<TService>(_ => Substitute.For<TService>());
        return services;
    }
}

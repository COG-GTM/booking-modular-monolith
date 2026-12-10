using System.Security.Claims;
using BuildingBlocks.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BuildingBlocks.Web;

public static class HttpEventDispatchingExtensions
{
    public static IServiceCollection AddHttpEventDispatching(this IServiceCollection services)
    {
        services.AddEventDispatching();
        services.AddHttpContextAccessor();
        services.TryAddScoped<IEventHeaders, HttpEventHeaders>();
        return services;
    }
}

internal sealed class HttpEventHeaders(IHttpContextAccessor accessor) : IEventHeaders
{
    public IDictionary<string, object?> GetHeaders()
    {
        var context = accessor.HttpContext;
        return new Dictionary<string, object?>
        {
            ["CorrelationId"] = context?.GetCorrelationId(),
            ["UserId"] = context?.User.FindFirstValue(ClaimTypes.NameIdentifier),
            ["UserName"] = context?.User.FindFirstValue(ClaimTypes.Name)
        };
    }
}

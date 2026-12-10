using Gateway.Middleware;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Gateway.Test;

public sealed class CorrelationIdMiddlewareTests
{
    [Fact]
    public async Task valid_correlation_ids_are_normalized_before_dispatch()
    {
        var id = Guid.NewGuid();
        var context = new DefaultHttpContext();
        context.Request.Headers[CorrelationIdMiddleware.HeaderName] = id.ToString("B").ToUpperInvariant();
        var dispatched = false;
        var middleware = new CorrelationIdMiddleware(nextContext =>
        {
            dispatched = true;
            Assert.Equal(id.ToString("N"), nextContext.Request.Headers[CorrelationIdMiddleware.HeaderName].ToString());
            Assert.Equal(id.ToString("N"), nextContext.Items[CorrelationIdMiddleware.HeaderName]);
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.True(dispatched);
    }
}

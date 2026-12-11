namespace Gateway.Middleware;

// Guarantees every proxied request carries a GUID correlation id (the monolith parses it as a Guid)
// and echoes it on the response.
public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string HeaderName = "correlationId";

    public Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers[HeaderName].ToString();

        if (!Guid.TryParse(correlationId, out var parsed))
            parsed = Guid.NewGuid();

        correlationId = parsed.ToString("N");
        context.Request.Headers[HeaderName] = correlationId;
        context.Items[HeaderName] = correlationId;

        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        return next(context);
    }
}

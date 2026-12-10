using Booking.Configuration;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Microsoft.Extensions.Options;

namespace Booking.Extensions.Infrastructure;

internal sealed class GrpcDeadlineInterceptor(IOptions<GrpcOptions> options) : Interceptor
{
    public override AsyncUnaryCall<TResponse> AsyncUnaryCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        AsyncUnaryCallContinuation<TRequest, TResponse> continuation
    ) => continuation(request, ApplyDeadline(context));

    public override TResponse BlockingUnaryCall<TRequest, TResponse>(
        TRequest request,
        ClientInterceptorContext<TRequest, TResponse> context,
        BlockingUnaryCallContinuation<TRequest, TResponse> continuation
    ) => continuation(request, ApplyDeadline(context));

    private ClientInterceptorContext<TRequest, TResponse> ApplyDeadline<TRequest, TResponse>(
        ClientInterceptorContext<TRequest, TResponse> context
    )
        where TRequest : class
        where TResponse : class
    {
        var limit = DateTime.UtcNow + options.Value.Deadline;
        return context.Options.Deadline is { } deadline && deadline <= limit
            ? context
            : new(context.Method, context.Host, context.Options.WithDeadline(limit));
    }
}

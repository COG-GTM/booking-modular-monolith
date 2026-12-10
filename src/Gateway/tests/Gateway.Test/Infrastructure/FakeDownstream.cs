using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Gateway.Test.Infrastructure;

public sealed record RecordedRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers);

// A real Kestrel host standing in for the monolith or an extracted service; records what the gateway forwards.
public sealed class FakeDownstream : IAsyncDisposable
{
    private readonly WebApplication _app;

    private FakeDownstream(string name, WebApplication app, string baseAddress)
    {
        Name = name;
        _app = app;
        BaseAddress = baseAddress;
    }

    public string Name { get; }

    public string BaseAddress { get; }

    public ConcurrentQueue<RecordedRequest> Requests { get; } = new();

    public static async Task<FakeDownstream> StartAsync(string name, TestTokenIssuer? issuer = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseKestrel().UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();

        var app = builder.Build();
        FakeDownstream? downstream = null;

        app.Run(async context =>
        {
            var path = context.Request.Path.Value ?? "/";

            if (issuer is not null && path == "/.well-known/openid-configuration")
            {
                var self = $"{context.Request.Scheme}://{context.Request.Host}";
                await context.Response.WriteAsJsonAsync(
                    new { issuer = issuer.Issuer, jwks_uri = $"{self}/.well-known/openid-configuration/jwks" }
                );
                return;
            }

            if (issuer is not null && path == "/.well-known/openid-configuration/jwks")
            {
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(issuer.JwksJson);
                return;
            }

            downstream!.Requests.Enqueue(
                new RecordedRequest(
                    context.Request.Method,
                    path,
                    context.Request.Headers.ToDictionary(
                        h => h.Key,
                        h => h.Value.ToString(),
                        StringComparer.OrdinalIgnoreCase
                    )
                )
            );

            await context.Response.WriteAsJsonAsync(new { downstream = name, path });
        });

        await app.StartAsync();

        var address = app
            .Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.First();

        downstream = new FakeDownstream(name, app, address);
        return downstream;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

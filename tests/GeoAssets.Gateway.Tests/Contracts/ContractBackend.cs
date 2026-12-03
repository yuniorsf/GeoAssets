using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;

namespace GeoAssets.Gateway.Tests.Contracts;

/// <summary>
/// XD01-528: one downstream host of the gateway as an in-process <see cref="TestServer"/> at <see cref="Authority"/> — the
/// kernel, a kernel silo, NeutralOperator, IpBilling, FieldService — that records every request exactly as it arrived and
/// answers like a real host does to the browser: JSON naming itself, the <c>Vary</c> a tile route sends, and its own CORS
/// headers (which the gateway must drop). <paramref name="pipeline"/>, when given, runs before that answer — a host's own
/// middleware, e.g. the chassis' <c>UseKernelFailureTranslation()</c>.
/// </summary>
internal sealed class ContractBackend : IAsyncDisposable
{
    public const string VaryOfATileRoute = "X-Tenant-Domain, Accept-Encoding";

    private readonly ConcurrentQueue<ContractForwardedRequest> _seen = new();
    private WebApplication _app = null!;

    private ContractBackend(string name, string authority)
    {
        Name = name;
        Authority = authority;
    }

    public string Name { get; }

    /// <summary>The destination's authority, e.g. <c>kernel.test</c>.</summary>
    public string Authority { get; }

    public string Address => $"http://{Authority}";

    public IReadOnlyList<ContractForwardedRequest> Requests => [.. _seen];

    public HttpMessageHandler Handler => _app.GetTestServer().CreateHandler();

    public static async Task<ContractBackend> StartAsync(string name, string authority, Action<WebApplication>? pipeline = null)
    {
        var backend = new ContractBackend(name, authority);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            context.Request.EnableBuffering();
            using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
            var body = await reader.ReadToEndAsync(context.RequestAborted);
            context.Request.Body.Position = 0;
            backend._seen.Enqueue(new ContractForwardedRequest(
                name,
                context.Request.Method,
                context.Request.Path.Value ?? string.Empty,
                context.Request.QueryString.Value ?? string.Empty,
                context.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase),
                body));
            await next(context);
        });
        pipeline?.Invoke(app);
        app.Run(async context =>
        {
            context.Response.Headers["X-Backend"] = name;
            context.Response.Headers.Vary = VaryOfATileRoute;
            context.Response.Headers.AccessControlAllowOrigin = "*";
            context.Response.Headers.AccessControlAllowCredentials = "true";
            context.Response.Headers.AccessControlExposeHeaders = "X-Backend";
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync($$"""{"backend":"{{name}}"}""", context.RequestAborted);
        });

        await app.StartAsync();
        backend._app = app;
        return backend;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

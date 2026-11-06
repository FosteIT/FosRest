using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FosRest.CompareModules;

/// <summary>A request as the server saw it.</summary>
public sealed record Recorded(string Method, string RawTarget, string? Authorization, string? ConsistencyLevel, string? ContentType, string Body);

/// <summary>A local server that records every request and answers with whatever the caller set up for the next call.</summary>
public sealed class Recorder : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly List<Recorded> _requests = [];

    private Recorder(WebApplication app) => _app = app;

    public string BaseUrl { get; private set; } = "";

    /// <summary>The status and JSON body every request gets until changed.</summary>
    public (int Status, string? Body) Response { get; set; } = (200, "{}");

    public static async Task<Recorder> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var recorder = new Recorder(app);
        app.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync();
            var target = context.Features.Get<IHttpRequestFeature>()!.RawTarget;
            lock (recorder._requests)
            {
                recorder._requests.Add(new Recorded(context.Request.Method, target,
                    context.Request.Headers.Authorization.FirstOrDefault(), context.Request.Headers["ConsistencyLevel"].FirstOrDefault(),
                    context.Request.ContentType, body));
            }
            var (status, json) = recorder.Response;
            context.Response.StatusCode = status;
            if (json is not null)
            {
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(json);
            }
        });
        await app.StartAsync();
        recorder.BaseUrl = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        return recorder;
    }

    /// <summary>The requests recorded since the last call.</summary>
    public List<Recorded> Take()
    {
        lock (_requests)
        {
            var taken = _requests.ToList();
            _requests.Clear();
            return taken;
        }
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}

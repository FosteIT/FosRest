using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Text.Json.Nodes;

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

    /// <summary>
    /// Requests are JSON-RPC envelopes (FortiManager): with no <see cref="Response"/> body, each is answered from its own
    /// method and url - a sign-in with a session, a get with <see cref="ListAnswer"/>'s list or an object, a delete with
    /// nothing, anything else with what it made - or, with <see cref="RpcError"/>, an error status.
    /// </summary>
    public bool JsonRpc { get; set; }
    public bool ListAnswer { get; set; }
    public bool RpcError { get; set; }

    private string RpcAnswer(string body)
    {
        JsonNode? envelope = null;
        try { envelope = JsonNode.Parse(body); } catch (System.Text.Json.JsonException) { }
        var method = envelope?["method"]?.GetValue<string>();
        var url = envelope?["params"]?[0]?["url"]?.GetValue<string>();
        var result = new JsonObject { ["url"] = url };
        var reply = new JsonObject { ["id"] = envelope?["id"]?.DeepClone() ?? 1 };
        if (method == "exec" && url == "/sys/login/user")
        {
            result["status"] = new JsonObject { ["code"] = 0, ["message"] = "OK" };
            reply["session"] = "test-key";
        }
        else if (RpcError) result["status"] = new JsonObject { ["code"] = -3, ["message"] = "Object does not exist" };
        else
        {
            result["status"] = new JsonObject { ["code"] = 0, ["message"] = "OK" };
            if (method == "get")
                result["data"] = ListAnswer ? JsonNode.Parse("""[{"name":"a","n":1},{"name":"b","n":2}]""") : JsonNode.Parse("""{"name":"single"}""");
            else if (method != "delete") result["data"] = JsonNode.Parse("""{"name":"created"}""");
        }
        reply["result"] = new JsonArray(result);
        return reply.ToJsonString();
    }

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
            if (recorder.JsonRpc && json is null) json = recorder.RpcAnswer(body);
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

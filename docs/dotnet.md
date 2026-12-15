# Using a generated .NET client

Every generated module has a client library beside it: the package `Fos.TOPdesk` (namespace `Fos.TOPdesk`) with a
`TOPdeskClient`. `fosrest build --pack` writes the packages to `out/packages/`; the projects are in `out/src/`. The
clients target .NET 10 and depend on `FosRest.Engine`.

## The client

```csharp
using FosRest.Engine;
using Fos.TOPdesk;

var topdesk = new TOPdeskClient();
await topdesk.Context.Sessions.ConnectAsync("TOPdesk", new ConnectOptions
{
    BaseUrl = "https://yourcompany.topdesk.net",
    Username = "api-user",
    Password = appPassword,
});

var incident = await topdesk.Incident.GetAsync(id);
await foreach (var item in topdesk.Incident.ListAsync())
    Console.WriteLine(item.Number);
```

A client has a property per resource, named after its noun without the engine's name (`Incident`, `IncidentAction`).
Each has the methods the API supports:

| Method | |
|---|---|
| `ListAsync(...)` | Every item, as an `IAsyncEnumerable`, page by page as you read. |
| `GetAsync(..., id)` | One item. |
| `CreateAsync(..., body)` | Creates one. |
| `UpdateAsync(..., id, body)` | Changes one. |
| `DeleteAsync(..., id)` | Deletes one. |

Path placeholders come first (`ListAsync(siteId)`), then a query object for the API's query parameters, then
`apiVersion` and a `CancellationToken`. A body is a class of the resource's properties, and only the ones you set are
sent. Operation cmdlets' calls are on `client.Operations`: `InvokeIncidentArchiveAsync(...)`.

An operation whose answer is a file returns a `FosRestDownload` - `Content` (the bytes), `ContentType`, `FileName` (the
name the API suggests, never a path) and `SaveAsync(path)` - or null for a 404 the engine tolerates. A body that is a
file's bytes is a `Stream`; one that is text as it is, a `string`:

```csharp
var snapshot = await unifi.Operations.GetUniFiProtectCameraSnapshotAsync(cameraId);
if (snapshot is not null) await snapshot.SaveAsync("snapshot.jpg");
```

`ConnectOptions` holds what any sign-in needs (`ApiKey`, `Username`/`Password`, `TenantId`, `ClientId`, `ClientSecret`,
`RefreshToken`, `BaseUrl`, `AuthScheme` to pick one of the engine's other schemes); set the ones the engine's scheme
uses. See [Signing in](authentication.md).

## Typed models

With `"models": true` on the source, answers are classes made from the spec's schemas: `GetAsync` returns an
`Incident`, `ListAsync` streams them. `GetJsonAsync`, `ListJsonAsync` and the rest beside them return the JSON as sent
(`JsonNode`). Without models, the plain methods return `JsonNode`.

- `$ref`'d schemas are named after their definitions, inline ones after where they are. `allOf` is flattened. An answer
  that is one of several object shapes (`oneOf`/`anyOf`) is one model with the properties of them all, and a property
  the alternatives type differently stays JSON.
- Every property is nullable. Properties the spec doesn't describe are in `AdditionalProperties`.
- Reading is lenient where APIs are: numbers sent as strings, dates with `+0000` offsets, a number where a string was
  promised. An answer that still doesn't fit is a `FosRestException` naming the model and the JSON path.
- Serialization is source-generated, so trimmed and native AOT apps work.

The drafted models are in `out/ResourceConfig/Models/<Module>.json`, a file you can review.

## Errors

A failed call throws `FosRestApiException`, with `StatusCode`, `ErrorCode` and `ErrorMessage` read from the answer as the
engine says, and `ResponseBody`. Throttling (429) and gateway timeouts (504) are retried first. A 404 is an error, or
`null` and no items, as the engine's `notFoundBehavior` says.

## Contexts

Engines and sessions live in a `FosRestContext`. `new TOPdeskClient()` uses the process-wide `FosRestContext.Default`,
which PowerShell's Connect cmdlets also use. Give a client a context of its own to keep its sessions apart, or to change
the HTTP handler, timeout or retries:

```csharp
using var context = new FosRestContext(new FosRestContextOptions { Timeout = TimeSpan.FromSeconds(30), MaxRetries = 3 });
var topdesk = new TOPdeskClient(context);
```

## Dependency injection

`FosRest.Extensions.DependencyInjection` adds generated clients to an `IServiceCollection`, with named connections:
one host and account each, so one app can use one TOPdesk, or one per customer.

```csharp
// One TOPdesk: inject TOPdeskClient. Settings from "TOPdesk": BaseUrl, Username, Password.
builder.Services.AddFosRest().AddClient<TOPdeskClient>(builder.Configuration.GetSection("TOPdesk"));

// One per customer: "TOPdesk:Customers:acme:BaseUrl", ":Username", ":Password".
// Inject IFosRestClientFactory<TOPdeskClient>.
builder.Services.AddFosRest()
    .AddClient<TOPdeskClient>()
    .AddConnections(builder.Configuration.GetSection("TOPdesk:Customers"));

var incident = await factory.For("acme").Incident.GetAsync(id);
```

- A connection's section holds `ConnectOptions`' properties. A client that calls several engines takes a child section
  per engine, named after it.
- Each connection has its own `FosRestContext`, so sessions never cross. All of them share `IHttpClientFactory`'s
  connections and log to `ILogger`, tagged with the connection's name.
- Credentials are read when a connection is first used, and again after a configuration reload.
- Connections from somewhere else, such as a customer database or a vault: implement `IFosRestConnectionSource` and add
  it with `.AddSource<T>()`. Call `factory.Reset("acme")` after a change. `.AddConnection(name, options)` adds one in code.
- A name no source knows fails. There is no fallback to another connection.
- Which customers a user may reach is the app's to check before `For(...)`.

Server defaults, set with `AddFosRest(o => ...)`: a 100-second timeout, 3 retries with short waits, no person's sign-in
(nobody is there to enter a code or open a browser), and nothing remembered on disk.

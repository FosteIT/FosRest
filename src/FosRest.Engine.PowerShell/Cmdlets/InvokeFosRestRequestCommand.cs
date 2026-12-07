using System.Collections;
using System.Management.Automation;

namespace FosRest.Engine.PowerShell.Cmdlets;

/// <summary>
/// <para type="synopsis">Calls a registered engine with GET, POST, PATCH, PUT or DELETE, following every page.</para>
/// <para type="description">Base URL, API version, paging, items envelope, error shape and auth come from the engine. List responses
/// are written item by item as pages arrive. A failed GET is a warning; any other failed method is a terminating error.
/// Also the escape hatch for anything generated cmdlets don't cover. Anything but a GET honours -WhatIf and -Confirm.</para>
/// </summary>
/// <example><code>Invoke-FosRestRequest -Engine Graph -Get -Resource (New-FosRestUri -Resource users -Select id,displayName)</code></example>
[Cmdlet(VerbsLifecycle.Invoke, "FosRestRequest", DefaultParameterSetName = "GET", SupportsShouldProcess = true)]
[OutputType(typeof(PSObject))]
public sealed class InvokeFosRestRequestCommand : InvokeRequestCmdletBase
{
    /// <summary><para type="description">The registered engine to call (see Register-FosRestEngine).</para></summary>
    [Parameter(Mandatory = true)]
    [ValidateNotNullOrEmpty]
    public string Engine { get; set; } = null!;

    protected override string TargetEngine => Engine;
}

/// <summary>Invoke-FosRestRequest's behaviour, for generated <c>Invoke-&lt;Prefix&gt;&lt;Engine&gt;Request</c> cmdlets with the engine fixed.</summary>
public abstract class InvokeRequestCmdletBase : AsyncPSCmdlet
{
    protected abstract string TargetEngine { get; }

    /// <summary><para type="description">Send a GET, following every page.</para></summary>
    [Parameter(Mandatory = true, ParameterSetName = "GET")] public SwitchParameter Get { get; set; }
    /// <summary><para type="description">Send a POST with -Body.</para></summary>
    [Parameter(Mandatory = true, ParameterSetName = "POST")] public SwitchParameter Post { get; set; }
    /// <summary><para type="description">Send a PATCH with -Body.</para></summary>
    [Parameter(Mandatory = true, ParameterSetName = "PATCH")] public SwitchParameter Patch { get; set; }
    /// <summary><para type="description">Send a PUT with -Body.</para></summary>
    [Parameter(Mandatory = true, ParameterSetName = "PUT")] public SwitchParameter Put { get; set; }
    /// <summary><para type="description">Send a DELETE.</para></summary>
    [Parameter(Mandatory = true, ParameterSetName = "DELETE")] public SwitchParameter Delete { get; set; }

    /// <summary><para type="description">Path under the engine's base URL, optionally with a query string. A full http(s) URL skips the base URL and API version.</para></summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true)]
    [ValidateNotNullOrEmpty]
    public string Resource { get; set; } = null!;

    /// <summary><para type="description">A JSON string, sent as it is, or an object (hashtable, PSCustomObject, array) converted to JSON.</para></summary>
    [Parameter(Mandatory = true, ParameterSetName = "POST")]
    [Parameter(Mandatory = true, ParameterSetName = "PATCH")]
    [Parameter(Mandatory = true, ParameterSetName = "PUT")]
    [Parameter(ParameterSetName = "DELETE")]
    public object? Body { get; set; }

    /// <summary><para type="description">Sent instead of the session's credential.</para></summary>
    [Parameter] [ValidateNotNullOrEmpty] public string? AccessToken { get; set; }
    /// <summary><para type="description">Extra request headers; they win over the auth header.</para></summary>
    [Parameter] public Hashtable? Headers { get; set; }
    /// <summary><para type="description">Overrides the engine's default API version.</para></summary>
    [Parameter] public string? APIVersion { get; set; }
    /// <summary><para type="description">The request body's content type. Default application/json.</para></summary>
    [Parameter] public string ContentType { get; set; } = "application/json";
    /// <summary><para type="description">For a JSON-RPC engine: the method to send rather than the one -Get, -Post, -Put, -Patch or -Delete stands for, e.g. exec.</para></summary>
    [Parameter] [ValidateNotNullOrEmpty] public string? RpcMethod { get; set; }

    protected override async Task ProcessRecordAsync()
    {
        var method = ParameterSetName switch
        {
            "POST" => HttpMethod.Post,
            "PATCH" => HttpMethod.Patch,
            "PUT" => HttpMethod.Put,
            "DELETE" => HttpMethod.Delete,
            _ => HttpMethod.Get,
        };
        // A GET changes nothing; anything else asks first when -WhatIf or -Confirm says so.
        if (method != HttpMethod.Get && !ShouldProcess($"{TargetEngine} {Resource}", method.Method)) return;
        var request = new FosRestRequest
        {
            Engine = TargetEngine,
            Method = method,
            Resource = Resource,
            Body = PSJson.ToRequestBody(Body),
            ContentType = ContentType,
            ApiVersion = APIVersion,
            AccessToken = AccessToken,
            RpcMethod = RpcMethod,
            Headers = Headers?.Cast<DictionaryEntry>().ToDictionary(e => e.Key.ToString()!, e => e.Value?.ToString() ?? string.Empty, StringComparer.OrdinalIgnoreCase),
        };

        try
        {
            await WriteItemsAsync(FosRest.Client.StreamAsync(request, EngineHost, CancellationToken));
        }
        catch (FosRestApiException ex) when (method == HttpMethod.Get)
        {
            // Items already written stay written; the failure is reported, not thrown, as Invoke-FosRestRequest always did for GET.
            WriteWarning(ex.Message);
        }
    }
}

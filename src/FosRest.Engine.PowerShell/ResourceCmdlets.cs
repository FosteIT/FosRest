using System.Management.Automation;
using System.Text.Json.Nodes;

namespace FosRest.Engine.PowerShell;

/// <summary>What every generated resource cmdlet shares: <c>-APIVersion</c> and writing engine results to the pipeline.</summary>
public abstract class FosRestResourceCmdlet : AsyncPSCmdlet
{
    /// <summary><para type="description">The API version to call. Defaults to the version the resource was generated from.</para></summary>
    [Parameter]
    public string? APIVersion { get; set; }

    /// <summary>Whether the caller gave <paramref name="parameterName"/> - only bound parameters go into a request body.</summary>
    protected bool IsBound(string parameterName) => MyInvocation.BoundParameters.ContainsKey(parameterName);

    /// <summary>What -WhatIf and -Confirm name: the noun, and the path parameters that pick the item (<c>TOPdeskIncidentAction x1/a2</c>).</summary>
    protected static string TargetOf(string noun, params string?[] keys) => keys.Length == 0 ? noun : $"{noun} {string.Join("/", keys)}";

    /// <summary>A hashtable, PSCustomObject or array parameter as JSON.</summary>
    protected JsonNode? ToJson(object? value) => PSJson.ToJsonNode(value);

    /// <summary>A hashtable, PSCustomObject or array parameter standing for an object class of the module, under the API's names.</summary>
    protected JsonNode? ToJson(object? value, Type? shape) => PSJson.ToJsonNode(value, shape);

    /// <summary>Writes a response body: an array item by item, anything else as one object, an empty body not at all.</summary>
    protected void WriteResult(JsonNode? result) => WriteResult(result, null);

    /// <summary>
    /// Writes a response body as <see cref="WriteResult(JsonNode?)"/>, as the module's object class
    /// <paramref name="shape"/> when it has one (<see cref="PSJson.ToPSObject(JsonNode?, Type?)"/>).
    /// </summary>
    protected void WriteResult(JsonNode? result, Type? shape)
    {
        if (result is null) return;
        if (result is JsonArray array)
        {
            foreach (var item in array) WriteObject(PSJson.ToPSObject(item, shape));
        }
        else
        {
            WriteObject(PSJson.ToPSObject(result, shape));
        }
    }

    /// <summary>A failed read is a warning, not an error - what generated Get cmdlets have always done.</summary>
    protected async Task WarnOnFailureAsync(Func<Task> read)
    {
        try { await read(); }
        catch (FosRestApiException ex) { WriteWarning(ex.Message); }
    }
}

/// <summary>A generated <c>Get-</c> cmdlet for a resource with both a list and a get-by-id operation.</summary>
public abstract class FosRestGetCmdlet : FosRestResourceCmdlet
{
    protected const string ListSet = "List";
    protected const string GetSet = "Get";

    /// <summary><para type="description">One or more properties to include in the response ($select).</para></summary>
    [Parameter] public string[]? Select { get; set; }
    /// <summary><para type="description">One or more navigation properties to expand ($expand).</para></summary>
    [Parameter] public string[]? Expand { get; set; }
    /// <summary><para type="description">OData filter expression ($filter). List mode only.</para></summary>
    [Parameter(ParameterSetName = ListSet)] public string? Filter { get; set; }
    /// <summary><para type="description">Number of items per page ($top). List mode only.</para></summary>
    [Parameter(ParameterSetName = ListSet)] [ValidateRange(1, 999)] public int PageSize { get; set; }
    /// <summary><para type="description">OData orderby expression ($orderby). List mode only.</para></summary>
    [Parameter(ParameterSetName = ListSet)] public string? OrderBy { get; set; }

    protected bool IsGetMode => ParameterSetName == GetSet;

    /// <summary>The OData options given: all of them in list mode, $select and $expand in get mode.</summary>
    protected ODataQuery? Query => IsGetMode
        ? NullIfEmpty(new ODataQuery { Select = Select, Expand = Expand })
        : NullIfEmpty(new ODataQuery { Select = Select, Expand = Expand, Filter = Filter, Top = PageSize > 0 ? PageSize : null, OrderBy = OrderBy });

    /// <summary>Writes every item of a list, page by page; a failure is a warning.</summary>
    protected Task WriteListAsync(IAsyncEnumerable<JsonNode?> items) => WriteListAsync(items, null);
    protected Task WriteListAsync(IAsyncEnumerable<JsonNode?> items, Type? shape) => WarnOnFailureAsync(() => WriteItemsAsync(items, shape));

    /// <summary>Writes a single resource; a failure is a warning.</summary>
    protected Task WriteGetAsync(Task<JsonNode?> item) => WriteGetAsync(item, null);
    protected Task WriteGetAsync(Task<JsonNode?> item, Type? shape) => WarnOnFailureAsync(async () => WriteResult(await item, shape));

    private static ODataQuery? NullIfEmpty(ODataQuery q) =>
        q.Select is null && q.Expand is null && q.Filter is null && q.Top is null && q.OrderBy is null ? null : q;
}

/// <summary>A generated <c>Get-</c> cmdlet for a resource that can only be listed.</summary>
public abstract class FosRestListCmdlet : FosRestResourceCmdlet
{
    /// <summary><para type="description">One or more properties to include in the response ($select).</para></summary>
    [Parameter] public string[]? Select { get; set; }
    /// <summary><para type="description">One or more navigation properties to expand ($expand).</para></summary>
    [Parameter] public string[]? Expand { get; set; }
    /// <summary><para type="description">OData filter expression ($filter).</para></summary>
    [Parameter] public string? Filter { get; set; }
    /// <summary><para type="description">Number of items per page ($top).</para></summary>
    [Parameter] [ValidateRange(1, 999)] public int PageSize { get; set; }
    /// <summary><para type="description">OData orderby expression ($orderby).</para></summary>
    [Parameter] public string? OrderBy { get; set; }

    protected ODataQuery? Query => Select is null && Expand is null && Filter is null && PageSize <= 0 && OrderBy is null
        ? null
        : new ODataQuery { Select = Select, Expand = Expand, Filter = Filter, Top = PageSize > 0 ? PageSize : null, OrderBy = OrderBy };

    protected Task WriteListAsync(IAsyncEnumerable<JsonNode?> items) => WriteListAsync(items, null);
    protected Task WriteListAsync(IAsyncEnumerable<JsonNode?> items, Type? shape) => WarnOnFailureAsync(() => WriteItemsAsync(items, shape));
}

/// <summary>
/// A generated <c>Get-</c> cmdlet with List and Get modes whose query parameters are the ones the API declares
/// (TOPdesk's -Query, -Fields, -PageSize, ...) rather than OData's. The generated class declares them.
/// </summary>
public abstract class FosRestQueryGetCmdlet : FosRestResourceCmdlet
{
    protected bool IsGetMode => ParameterSetName == "Get";

    /// <summary>Writes every item of a list, page by page; a failure is a warning.</summary>
    protected Task WriteListAsync(IAsyncEnumerable<JsonNode?> items) => WriteListAsync(items, null);
    protected Task WriteListAsync(IAsyncEnumerable<JsonNode?> items, Type? shape) => WarnOnFailureAsync(() => WriteItemsAsync(items, shape));

    /// <summary>Writes a single resource; a failure is a warning.</summary>
    protected Task WriteGetAsync(Task<JsonNode?> item) => WriteGetAsync(item, null);
    protected Task WriteGetAsync(Task<JsonNode?> item, Type? shape) => WarnOnFailureAsync(async () => WriteResult(await item, shape));
}

/// <summary>A generated list-only <c>Get-</c> cmdlet whose query parameters are the ones the API declares.</summary>
public abstract class FosRestQueryListCmdlet : FosRestResourceCmdlet
{
    protected Task WriteListAsync(IAsyncEnumerable<JsonNode?> items) => WriteListAsync(items, null);
    protected Task WriteListAsync(IAsyncEnumerable<JsonNode?> items, Type? shape) => WarnOnFailureAsync(() => WriteItemsAsync(items, shape));
}

/// <summary>A generated <c>New-</c> or <c>Set-</c> cmdlet. A failure is a terminating error.</summary>
public abstract class FosRestWriteCmdlet : FosRestResourceCmdlet
{
    protected Task WriteResultAsync(Task<JsonNode?> result) => WriteResultAsync(result, null);
    protected async Task WriteResultAsync(Task<JsonNode?> result, Type? shape) => WriteResult(await result, shape);
}

/// <summary>
/// A generated operation cmdlet - one request that isn't a resource's Get/New/Set/Remove: an action, an upload, a
/// link. Writes the answer; a failure is a terminating error.
/// </summary>
public abstract class FosRestOperationCmdlet : FosRestResourceCmdlet
{
    protected Task WriteResultAsync(Task<JsonNode?> result) => WriteResultAsync(result, null);
    protected async Task WriteResultAsync(Task<JsonNode?> result, Type? shape) => WriteResult(await result, shape);

    /// <summary>
    /// An answer that isn't JSON: with <paramref name="outFile"/>, written there (into it, by the suggested name, if
    /// it is a folder) and the file written to the pipeline; without, the download itself - bytes, type and name.
    /// </summary>
    protected async Task WriteDownloadAsync(Task<FosRestDownload?> download, string? outFile)
    {
        if (await download is not { } file) return;
        if (string.IsNullOrEmpty(outFile)) { WriteObject(file); return; }
        var path = ResolvePath(outFile);
        if (Directory.Exists(path)) path = Path.Combine(path, file.FileName ?? "download");
        await file.SaveAsync(path, CancellationToken);
        WriteObject(new FileInfo(path));
    }

    /// <summary>-Body as JSON: a string is taken as JSON text (or, if it isn't any, as a JSON string); anything else is converted.</summary>
    protected JsonNode? ToJsonBody(object? value)
    {
        if ((value is PSObject pso ? pso.BaseObject : value) is not string text) return ToJson(value);
        try { return JsonNode.Parse(text); }
        catch (System.Text.Json.JsonException) { return JsonValue.Create(text); }
    }

    /// <summary>A path as PowerShell resolves it - relative to the current location, <c>~</c> and PSDrives included.</summary>
    protected string ResolvePath(string path) => SessionState.Path.GetUnresolvedProviderPathFromPSPath(path);

    /// <summary>A form field's value as text: booleans as <c>true</c>/<c>false</c>, numbers and dates invariant.</summary>
    protected static string FormValue(object? value) => (value is PSObject pso ? pso.BaseObject : value) switch
    {
        null => "",
        bool b => b ? "true" : "false",
        SwitchParameter s => s.IsPresent ? "true" : "false",
        DateTime d => d.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        var other => other.ToString() ?? "",
    };
}

/// <summary>A generated <c>Remove-</c> cmdlet: writes $true, or a warning and $false when the delete fails.</summary>
public abstract class FosRestRemoveCmdlet : FosRestResourceCmdlet
{
    protected async Task WriteRemoveAsync(string noun, Task delete)
    {
        try
        {
            await delete;
            WriteObject(true);
        }
        catch (FosRestApiException ex)
        {
            WriteWarning($"Failed to remove {noun}: {ex.Message}");
            WriteObject(false);
        }
    }
}

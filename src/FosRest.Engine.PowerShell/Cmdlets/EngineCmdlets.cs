using System.Management.Automation;

namespace FosRest.Engine.PowerShell.Cmdlets;

/// <summary>
/// <para type="synopsis">Registers, or replaces, a REST API engine: base URL, versioning, paging and error shape, and auth scheme.</para>
/// <para type="description">Everything Invoke-FosRestRequest knows about an API comes from its engine; there is no per-API code.
/// Graph, Azure, PartnerCenter, Defender and PowerBI are registered already. Engines are process-wide, so every runspace sees them.</para>
/// </summary>
[Cmdlet(VerbsLifecycle.Register, "FosRestEngine", DefaultParameterSetName = ByParameters)]
[OutputType(typeof(EngineConfig))]
public sealed class RegisterFosRestEngineCommand : PSCmdlet
{
    private const string ByParameters = "Parameters";
    private const string ByConfig = "Config";

    /// <summary><para type="description">An engine definition to register as it is - e.g. from Get-FosRestEngineConfig, or [FosRest.Engine.EngineConfig]::FromJson(...).</para></summary>
    [Parameter(Mandatory = true, ParameterSetName = ByConfig, ValueFromPipeline = true)]
    public EngineConfig Config { get; set; } = null!;

    /// <summary><para type="description">The engine's name: what -Engine, and the cmdlets generated for it, call it by.</para></summary>
    [Parameter(Mandatory = true, ParameterSetName = ByParameters, Position = 0)]
    [ValidateNotNullOrEmpty]
    public string Name { get; set; } = null!;

    /// <summary><para type="description">The API's base URL, e.g. https://api.example.com. Resource paths go below it.</para></summary>
    [Parameter(Mandatory = true, ParameterSetName = ByParameters, Position = 1)]
    [ValidateNotNullOrEmpty]
    public string BaseUrl { get; set; } = null!;

    /// <inheritdoc cref="EngineConfig.ApiVersionMode"/>
    [Parameter(ParameterSetName = ByParameters)] public ApiVersionMode ApiVersionMode { get; set; }
    /// <inheritdoc cref="EngineConfig.ApiVersionRequired"/>
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter ApiVersionRequired { get; set; }
    /// <inheritdoc cref="EngineConfig.ApiVersionDefault"/>
    [Parameter(ParameterSetName = ByParameters)] public string? ApiVersionDefault { get; set; }
    /// <inheritdoc cref="EngineConfig.ApiVersionValidateSet"/>
    [Parameter(ParameterSetName = ByParameters)] public string[] ApiVersionValidateSet { get; set; } = [];
    /// <inheritdoc cref="EngineConfig.EncodeFilter"/>
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter EncodeFilter { get; set; }
    /// <inheritdoc cref="EngineConfig.AddConsistencyLevel"/>
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter AddConsistencyLevel { get; set; }
    /// <inheritdoc cref="EngineConfig.NextLinkPath"/>
    [Parameter(ParameterSetName = ByParameters)] public string[] NextLinkPath { get; set; } = [];
    /// <inheritdoc cref="EngineConfig.NextLinkIsRelative"/>
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter NextLinkIsRelative { get; set; }
    /// <inheritdoc cref="EngineConfig.NextLinkHeaderName"/>
    [Parameter(ParameterSetName = ByParameters)] public string? NextLinkHeaderName { get; set; }
    /// <inheritdoc cref="EngineConfig.ItemsPaths"/>
    [Parameter(ParameterSetName = ByParameters)] [AllowEmptyCollection] public string[] ItemsPaths { get; set; } = ["value"];
    /// <inheritdoc cref="EngineConfig.ResultPath"/>
    [Parameter(ParameterSetName = ByParameters)] public string[] ResultPath { get; set; } = [];
    /// <inheritdoc cref="EngineConfig.SingleResultInArray"/>
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter SingleResultInArray { get; set; }
    /// <inheritdoc cref="EngineConfig.PageParamName"/>
    [Parameter(ParameterSetName = ByParameters)] public string? PageParamName { get; set; }
    /// <inheritdoc cref="EngineConfig.PageStartValue"/>
    [Parameter(ParameterSetName = ByParameters)] public int PageStartValue { get; set; } = 1;
    /// <inheritdoc cref="EngineConfig.PageValuePath"/>
    [Parameter(ParameterSetName = ByParameters)] public string[] PageValuePath { get; set; } = [];
    /// <inheritdoc cref="EngineConfig.TotalCountPath"/>
    [Parameter(ParameterSetName = ByParameters)] public string[] TotalCountPath { get; set; } = [];
    /// <inheritdoc cref="EngineConfig.EmptyCountPath"/>
    [Parameter(ParameterSetName = ByParameters)] public string[] EmptyCountPath { get; set; } = [];
    /// <inheritdoc cref="EngineConfig.ErrorMessagePath"/>
    [Parameter(ParameterSetName = ByParameters)] public string[] ErrorMessagePath { get; set; } = [];
    /// <inheritdoc cref="EngineConfig.ErrorCodePath"/>
    [Parameter(ParameterSetName = ByParameters)] public string[] ErrorCodePath { get; set; } = [];
    /// <inheritdoc cref="EngineConfig.NotFoundBehavior"/>
    [Parameter(ParameterSetName = ByParameters)] public NotFoundBehavior NotFoundBehavior { get; set; }
    /// <inheritdoc cref="EngineConfig.NotFoundMessage"/>
    [Parameter(ParameterSetName = ByParameters)] public string? NotFoundMessage { get; set; }
    /// <inheritdoc cref="EngineConfig.AuthHeaderName"/>
    [Parameter(ParameterSetName = ByParameters)] public string AuthHeaderName { get; set; } = "Authorization";
    /// <inheritdoc cref="EngineConfig.AuthHeaderValueTemplate"/>
    [Parameter(ParameterSetName = ByParameters)] public string AuthHeaderValueTemplate { get; set; } = "Bearer {0}";
    /// <inheritdoc cref="EngineConfig.AuthLocation"/>
    [Parameter(ParameterSetName = ByParameters)] public AuthLocation AuthLocation { get; set; }
    /// <inheritdoc cref="EngineConfig.AuthQueryParamName"/>
    [Parameter(ParameterSetName = ByParameters)] public string AuthQueryParamName { get; set; } = "access_token";
    /// <inheritdoc cref="EngineConfig.SkipCertificateCheck"/>
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter SkipCertificateCheck { get; set; }
    /// <inheritdoc cref="EngineConfig.AuthScheme"/>
    [Parameter(ParameterSetName = ByParameters)] public AuthScheme AuthScheme { get; set; }
    /// <inheritdoc cref="EngineConfig.TokenUrl"/>
    [Parameter(ParameterSetName = ByParameters)] public string? TokenUrl { get; set; }
    /// <inheritdoc cref="EngineConfig.TokenRequestJson"/>
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter TokenRequestJson { get; set; }
    /// <summary><para type="description">A JSON-RPC API (FortiManager's envelope, endpoint /jsonrpc): requests are sent as envelopes and answers unwrapped. For other field names, use -Config.</para></summary>
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter JsonRpc { get; set; }
    /// <inheritdoc cref="EngineConfig.DefaultScope"/>
    [Parameter(ParameterSetName = ByParameters)] public string? DefaultScope { get; set; }
    /// <inheritdoc cref="EngineConfig.AuthPluginName"/>
    [Parameter(ParameterSetName = ByParameters)] public string? AuthPluginName { get; set; }
    /// <inheritdoc cref="EngineConfig.SuppressAuthHeader"/>
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter SuppressAuthHeader { get; set; }

    /// <summary><para type="description">Return the registered engine.</para></summary>
    [Parameter] public SwitchParameter PassThru { get; set; }

    protected override void ProcessRecord()
    {
        var config = ParameterSetName == ByConfig ? Config : new EngineConfig
        {
            Name = Name,
            BaseUrl = BaseUrl,
            ApiVersionMode = ApiVersionMode,
            ApiVersionRequired = ApiVersionRequired,
            ApiVersionDefault = ApiVersionDefault,
            ApiVersionValidateSet = ApiVersionValidateSet,
            EncodeFilter = EncodeFilter,
            AddConsistencyLevel = AddConsistencyLevel,
            NextLinkPath = NextLinkPath,
            NextLinkIsRelative = NextLinkIsRelative,
            NextLinkHeaderName = NextLinkHeaderName,
            ItemsPaths = ItemsPaths,
            ResultPath = ResultPath,
            SingleResultInArray = SingleResultInArray,
            PageParamName = PageParamName,
            PageStartValue = PageStartValue,
            PageValuePath = PageValuePath,
            TotalCountPath = TotalCountPath,
            EmptyCountPath = EmptyCountPath,
            ErrorMessagePath = ErrorMessagePath,
            ErrorCodePath = ErrorCodePath,
            NotFoundBehavior = NotFoundBehavior,
            NotFoundMessage = NotFoundMessage,
            AuthHeaderName = AuthHeaderName,
            AuthHeaderValueTemplate = AuthHeaderValueTemplate,
            AuthLocation = AuthLocation,
            AuthQueryParamName = AuthQueryParamName,
            SkipCertificateCheck = SkipCertificateCheck,
            AuthScheme = AuthScheme,
            TokenUrl = TokenUrl,
            TokenRequestJson = TokenRequestJson,
            JsonRpc = JsonRpc ? new JsonRpcConfig() : null,
            DefaultScope = DefaultScope,
            AuthPluginName = AuthPluginName,
            SuppressAuthHeader = SuppressAuthHeader,
        };
        FosRestContext.Default.Engines.Register(config);
        if (PassThru) WriteObject(config);
    }
}

/// <summary>
/// <para type="synopsis">Gets a registered engine's configuration, or every engine's.</para>
/// </summary>
[Cmdlet(VerbsCommon.Get, "FosRestEngineConfig")]
[OutputType(typeof(EngineConfig))]
public sealed class GetFosRestEngineConfigCommand : PSCmdlet
{
    /// <summary><para type="description">The engine to show. Without it, every registered engine.</para></summary>
    [Parameter(Position = 0, ValueFromPipeline = true)]
    [Alias("Name")]
    public string? Engine { get; set; }

    protected override void ProcessRecord()
    {
        var engines = FosRestContext.Default.Engines;
        if (Engine is null)
        {
            foreach (var name in engines.Names) WriteObject(engines.Get(name));
            return;
        }
        try { WriteObject(engines.Get(Engine)); }
        catch (FosRestException ex) { ThrowTerminatingError(AsyncPSCmdlet.ToErrorRecord(ex, Engine)); }
    }
}

/// <summary>
/// <para type="synopsis">Tells whether an engine of that name is registered.</para>
/// </summary>
[Cmdlet(VerbsDiagnostic.Test, "FosRestEngineRegistered")]
[OutputType(typeof(bool))]
public sealed class TestFosRestEngineRegisteredCommand : PSCmdlet
{
    /// <summary><para type="description">The engine name to look for.</para></summary>
    [Parameter(Mandatory = true, Position = 0, ValueFromPipeline = true)]
    [Alias("Engine")]
    public string Name { get; set; } = null!;

    protected override void ProcessRecord() => WriteObject(FosRestContext.Default.Engines.Contains(Name));
}

/// <summary>
/// <para type="synopsis">Builds a resource path with OData query options ($select, $expand, $filter, $top, $orderby, $count).</para>
/// </summary>
[Cmdlet(VerbsCommon.New, "FosRestUri")]
[OutputType(typeof(string))]
public sealed class NewFosRestUriCommand : PSCmdlet
{
    /// <summary><para type="description">The resource path, e.g. users or subscriptions/{id}/resourceGroups.</para></summary>
    [Parameter(Mandatory = true, Position = 0)]
    [ValidateNotNullOrEmpty]
    public string Resource { get; set; } = null!;

    /// <summary><para type="description">Properties to return ($select).</para></summary>
    [Parameter] public string[]? Select { get; set; }
    /// <summary><para type="description">Related resources to include ($expand).</para></summary>
    [Parameter] public string[]? Expand { get; set; }
    /// <summary><para type="description">An OData filter expression ($filter).</para></summary>
    [Parameter] public string? Filter { get; set; }
    /// <summary><para type="description">Items per page ($top).</para></summary>
    [Parameter] [ValidateRange(1, 1000)] public int PageSize { get; set; }
    /// <summary><para type="description">The sort order ($orderby).</para></summary>
    [Parameter] public string? OrderBy { get; set; }
    /// <summary><para type="description">Ask for the total count too ($count=true).</para></summary>
    [Parameter] public SwitchParameter Count { get; set; }
    /// <summary><para type="description">URL-encode -Filter, as PartnerCenter, Defender and Power BI need.</para></summary>
    [Parameter] public SwitchParameter EncodeFilter { get; set; }

    protected override void ProcessRecord() => WriteObject(UriTools.BuildODataUri(
        Resource, Select, Expand, Filter, PageSize > 0 ? PageSize : null, OrderBy, Count, EncodeFilter));
}

/// <summary>
/// <para type="synopsis">Registers a custom login, refresh and logout flow for engines with auth scheme Custom.</para>
/// <para type="description">-Login gets Connect-FosRestSession's -PluginParams and returns @{ AccessToken = '...'; ExpiresOn = [datetime] (UTC, optional); State = (optional) }.
/// -Refresh gets that State when the token is within 60 seconds of expiry and returns the same shape. -Logout gets the State on Disconnect-FosRestSession.
/// Names are namespaced as Engine.Plugin, e.g. FortiManager.OnPrem.</para>
/// </summary>
[Cmdlet(VerbsLifecycle.Register, "FosRestAuthPlugin")]
public sealed class RegisterFosRestAuthPluginCommand : PSCmdlet
{
    /// <summary><para type="description">The plugin's name, namespaced as Engine.Plugin (e.g. FortiManager.OnPrem) - plugins from different modules share one registry.</para></summary>
    [Parameter(Mandatory = true, Position = 0)]
    public string Name { get; set; } = null!;

    /// <summary><para type="description">Signs in. Gets Connect-FosRestSession's -PluginParams; returns @{ AccessToken = ...; ExpiresOn = [datetime] (UTC, optional); State = (optional) }.</para></summary>
    [Parameter(Mandatory = true)] public ScriptBlock Login { get; set; } = null!;
    /// <summary><para type="description">Refreshes a token within 60 seconds of expiry. Gets the last State; returns the same shape as -Login. Optional.</para></summary>
    [Parameter] public ScriptBlock? Refresh { get; set; }
    /// <summary><para type="description">Signs out on the server when Disconnect-FosRestSession runs. Gets the last State. Optional.</para></summary>
    [Parameter] public ScriptBlock? Logout { get; set; }

    protected override void ProcessRecord()
    {
        try { FosRestContext.Default.AuthPlugins.Register(new ScriptBlockAuthPlugin(Name, Login, Refresh, Logout)); }
        catch (ArgumentException ex) { ThrowTerminatingError(AsyncPSCmdlet.ToErrorRecord(ex, Name)); }
    }
}

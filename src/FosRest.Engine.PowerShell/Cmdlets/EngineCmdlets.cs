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

    [Parameter(Mandatory = true, ParameterSetName = ByConfig, ValueFromPipeline = true)]
    public EngineConfig Config { get; set; } = null!;

    [Parameter(Mandatory = true, ParameterSetName = ByParameters, Position = 0)]
    [ValidateNotNullOrEmpty]
    public string Name { get; set; } = null!;

    [Parameter(Mandatory = true, ParameterSetName = ByParameters, Position = 1)]
    [ValidateNotNullOrEmpty]
    public string BaseUrl { get; set; } = null!;

    [Parameter(ParameterSetName = ByParameters)] public ApiVersionMode ApiVersionMode { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter ApiVersionRequired { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public string? ApiVersionDefault { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public string[] ApiVersionValidateSet { get; set; } = [];
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter EncodeFilter { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter AddConsistencyLevel { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public string[] NextLinkPath { get; set; } = [];
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter NextLinkIsRelative { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public string? NextLinkHeaderName { get; set; }
    [Parameter(ParameterSetName = ByParameters)] [AllowEmptyCollection] public string[] ItemsPaths { get; set; } = ["value"];
    [Parameter(ParameterSetName = ByParameters)] public string? PageParamName { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public int PageStartValue { get; set; } = 1;
    [Parameter(ParameterSetName = ByParameters)] public string[] PageValuePath { get; set; } = [];
    [Parameter(ParameterSetName = ByParameters)] public string[] TotalCountPath { get; set; } = [];
    [Parameter(ParameterSetName = ByParameters)] public string[] EmptyCountPath { get; set; } = [];
    [Parameter(ParameterSetName = ByParameters)] public string[] ErrorMessagePath { get; set; } = [];
    [Parameter(ParameterSetName = ByParameters)] public string[] ErrorCodePath { get; set; } = [];
    [Parameter(ParameterSetName = ByParameters)] public NotFoundBehavior NotFoundBehavior { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public string? NotFoundMessage { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public string AuthHeaderName { get; set; } = "Authorization";
    [Parameter(ParameterSetName = ByParameters)] public string AuthHeaderValueTemplate { get; set; } = "Bearer {0}";
    [Parameter(ParameterSetName = ByParameters)] public AuthLocation AuthLocation { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public string AuthQueryParamName { get; set; } = "access_token";
    [Parameter(ParameterSetName = ByParameters)] public SwitchParameter SkipCertificateCheck { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public AuthScheme AuthScheme { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public string? TokenUrl { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public string? DefaultScope { get; set; }
    [Parameter(ParameterSetName = ByParameters)] public string? AuthPluginName { get; set; }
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
    [Parameter(Mandatory = true, Position = 0)]
    [ValidateNotNullOrEmpty]
    public string Resource { get; set; } = null!;

    [Parameter] public string[]? Select { get; set; }
    [Parameter] public string[]? Expand { get; set; }
    [Parameter] public string? Filter { get; set; }
    [Parameter] [ValidateRange(1, 1000)] public int PageSize { get; set; }
    [Parameter] public string? OrderBy { get; set; }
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
    [Parameter(Mandatory = true, Position = 0)]
    public string Name { get; set; } = null!;

    [Parameter(Mandatory = true)] public ScriptBlock Login { get; set; } = null!;
    [Parameter] public ScriptBlock? Refresh { get; set; }
    [Parameter] public ScriptBlock? Logout { get; set; }

    protected override void ProcessRecord()
    {
        try { FosRestContext.Default.AuthPlugins.Register(new ScriptBlockAuthPlugin(Name, Login, Refresh, Logout)); }
        catch (ArgumentException ex) { ThrowTerminatingError(AsyncPSCmdlet.ToErrorRecord(ex, Name)); }
    }
}

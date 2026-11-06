function Get-FosRestEngineRegistry {
    <#
    .SYNOPSIS
        Internal: returns the module-scoped engine registry hashtable, seeding it with the
        built-in Microsoft engines on first access.
    .DESCRIPTION
        Replaces the old hardcoded ValidateSet('Graph','Azure','PartnerCenter','Defender','PowerBI')
        design — any number of engines (Microsoft or otherwise) can be registered at runtime via
        Register-FosRestEngine. The five Microsoft engines are seeded here purely for convenience/
        backward compatibility with already-generated PS.Graph/PS.Azure/etc. cmdlets; they are
        registered the exact same way a caller would register their own via Register-FosRestEngine,
        not special-cased.
    #>
    [CmdletBinding()]
    [OutputType([hashtable])]
    param()

    if (-not $Script:FosRestEngines) {
        $Script:FosRestEngines = @{}

        Register-FosRestEngine -Name 'Graph' -BaseUrl 'https://graph.microsoft.com' `
            -ApiVersionMode PathSegment -ApiVersionDefault 'v1.0' -ApiVersionValidateSet @('Beta', 'v1.0') `
            -AddConsistencyLevel `
            -NextLinkPath @('@odata.nextLink') -ItemsPaths @('value') -EmptyCountPath @('@odata.count') `
            -ErrorMessagePath @('error', 'message') -ErrorCodePath @('error', 'code') `
            -AuthScheme OAuth2RefreshToken -TokenUrl 'https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/token' -DefaultScope 'https://graph.microsoft.com/.default'

        Register-FosRestEngine -Name 'Azure' -BaseUrl 'https://management.azure.com' `
            -ApiVersionMode QueryParam -ApiVersionRequired `
            -NextLinkPath @('nextLink') -ItemsPaths @('value') -EmptyCountPath @('count') `
            -ErrorMessagePath @('error', 'message') -ErrorCodePath @('error', 'code') `
            -AuthScheme OAuth2RefreshToken -TokenUrl 'https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/token' -DefaultScope 'https://management.azure.com/.default'

        Register-FosRestEngine -Name 'PartnerCenter' -BaseUrl 'https://api.partnercenter.microsoft.com' `
            -ApiVersionMode PathSegment -ApiVersionDefault 'v1' -ApiVersionValidateSet @('v1') -EncodeFilter `
            -NextLinkPath @('links', 'next', 'uri') -NextLinkIsRelative -ItemsPaths @('items', 'value') -EmptyCountPath @('totalCount') `
            -ErrorMessagePath @('description') -ErrorCodePath @('errorCode') -NotFoundBehavior EmptyResult `
            -AuthScheme OAuth2RefreshToken -TokenUrl 'https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/token' -DefaultScope 'https://api.partnercenter.microsoft.com/.default'

        Register-FosRestEngine -Name 'Defender' -BaseUrl 'https://api.securitycenter.microsoft.com/api' `
            -ApiVersionMode None -EncodeFilter `
            -NextLinkPath @('@odata.nextLink') -ItemsPaths @('value') -EmptyCountPath @('@odata.count') `
            -ErrorMessagePath @('error', 'message') -ErrorCodePath @('error', 'code') `
            -AuthScheme OAuth2RefreshToken -TokenUrl 'https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/token' -DefaultScope 'https://api.securitycenter.microsoft.com/.default'

        Register-FosRestEngine -Name 'PowerBI' -BaseUrl 'https://api.powerbi.com/v1.0/myorg' `
            -ApiVersionMode None -EncodeFilter `
            -NextLinkPath @('@odata.nextLink') -ItemsPaths @('value') -EmptyCountPath @('@odata.count') `
            -ErrorMessagePath @('error', 'message') -ErrorCodePath @('error', 'code') `
            -NotFoundBehavior EmptyResultWithWarning -NotFoundMessage 'The account may have no Power BI Pro or Premium Per User licence, or the Power BI service is not enabled in this tenant.' `
            -AuthScheme OAuth2RefreshToken -TokenUrl 'https://login.microsoftonline.com/{TenantId}/oauth2/v2.0/token' -DefaultScope 'https://analysis.windows.net/powerbi/api/.default'
    }

    return $Script:FosRestEngines
}

#
# Module manifest for module 'FosRest'
#
# This is a DEV-TIME tool, not a runtime PSMud module. It is never referenced by any app's
# main.ps1 / Import-MudModule list — it is imported locally by a maintainer authoring new
# PS.* modules' cmdlets, used to generate them, then not needed again until the next
# addition.
#

@{
    RootModule        = 'FosRest.psm1'
    ModuleVersion      = '0.1.0'
    GUID               = 'a1f6c9e2-4b3d-4e7a-9c1f-2d8e6b5a7c30'
    Author             = 'Birk Foste'
    CompanyName        = 'Foste IT ApS'
    Copyright          = '(c) Birk Foste. All rights reserved.'
    Description        = 'Config-driven cmdlet generator — reads resource definitions (drafted from OpenAPI, Swagger or OData specs) and emits thin Get/New/Set/Remove wrapper cmdlets built on FosRest.Engine''s Invoke-FosRestRequest/New-FosRestUri.'
    PowerShellVersion  = '5.1'
    FunctionsToExport  = @(
        'Invoke-FosRestGenerate'
        'New-FosRestConfigDraft'
        'Invoke-FosRestBulkGenerate'
        'New-FosRestModule'
        'Update-FosRestModuleManifest'
        'Invoke-FosRestFromSpec'
        'Invoke-FosRestODataBulkGenerate'
        'Invoke-FosRestFromODataMetadata'
        'Resolve-FosRestSpecSource'
        'New-FosRestSwaggerConfigDraft'
        'Get-FosRestAzureSwaggerCatalog'
        'Invoke-FosRestSwaggerBulkGenerate'
        'Get-FosRestSwaggerDocument'
        'Get-FosRestSwaggerTopLevelPaths'
        'ConvertTo-FosRestSingularNoun'
        'ConvertTo-FosRestPascalCase'
        'Update-FosRestModuleLoader'
        'Export-FosRestModuleBundle'
        'Update-FosRestModuleBundle'
        'New-FosRestJsonRpcConfigDraft'
        'New-FosRestJsonRpcDialectConfigDraft'
        'Invoke-FosRestJsonRpcBulkGenerate'
    )
    CmdletsToExport    = @()
    AliasesToExport    = @()
}

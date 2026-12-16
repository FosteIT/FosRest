@{
    RootModule           = 'FosRest.Engine.PowerShell.dll'
    ModuleVersion        = '{{ModuleVersion}}'
    CompatiblePSEditions = @('Core')
    GUID                 = 'e0628388-0940-42b5-b873-9c8ec19b77cb'
    Author               = 'Birk Føste'
    CompanyName          = 'Foste IT ApS'
    Copyright            = 'Copyright (c) 2026 Foste IT ApS'
    Description          = 'Generic REST engine for any REST API: registered engines (base URL, paging and error shape, auth scheme), sessions with OAuth2/API key/Basic/custom auth and silent token refresh, and a paging request invoker. The runtime every FosRest-generated module runs on.'
    PowerShellVersion    = '7.6'

    CmdletsToExport      = @(
        'Connect-FosRestSession'
        'ConvertTo-FosRestJson'
        'Disconnect-FosRestSession'
        'Get-FosRestAccessToken'
        'Get-FosRestEngineConfig'
        'Get-FosRestSession'
        'Get-FosRestSessionAccessToken'
        'Invoke-FosRestRequest'
        'New-FosRestUri'
        'Register-FosRestAuthPlugin'
        'Register-FosRestEngine'
        'Test-FosRestEngineRegistered'
    )
    FunctionsToExport    = @()
    AliasesToExport      = @()
    VariablesToExport    = @()

    PrivateData          = @{
        PSData = @{
            Tags         = @('FosRest', 'REST', 'OpenAPI', 'OAuth2', 'API', 'PSEdition_Core', 'Windows', 'Linux', 'MacOS')
            ProjectUri   = 'https://github.com/FosteIT/FosRest'
            LicenseUri   = 'https://opensource.org/license/mit'
            ReleaseNotes = 'https://github.com/FosteIT/FosRest/releases/tag/v{{Version}}'
            Prerelease   = '{{Prerelease}}'
        }
    }
}

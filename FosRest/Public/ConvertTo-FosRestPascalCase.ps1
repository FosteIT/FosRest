function ConvertTo-FosRestPascalCase {
    <#
    .SYNOPSIS
        PascalCases an identifier properly — splits on any run of non-alphanumeric characters
        (hyphens, underscores, dots, spaces, ...) and capitalizes each resulting segment, rather
        than just uppercasing the first character and leaving the rest untouched.
    .DESCRIPTION
        A plain "capitalize first letter" pass on something like 'azure-kusto' (a real Azure spec
        catalog service folder name) produces 'Azure-kusto' — embedding a stray hyphen into a
        generated cmdlet noun or module name (e.g. 'Get-PSAzureAzure-kustoCluster'), which
        triggers PowerShell's "restricted characters" Import-Module warning since it breaks the
        single-hyphen Verb-Noun convention. PascalCasing properly gives 'AzureKusto' instead.
    .PARAMETER Value
        The identifier to PascalCase, e.g. a path segment, catalog service folder name, or
        property name.
    #>
    [CmdletBinding()]
    [OutputType([string])]
    param(
        [Parameter(Mandatory)]
        [string]$Value
    )

    $segments = @($Value -split '[^A-Za-z0-9]+' | Where-Object { $_ })
    if ($segments.Count -eq 0) { return $Value }

    return (($segments | ForEach-Object { $_.Substring(0, 1).ToUpper() + $_.Substring(1) }) -join '')
}

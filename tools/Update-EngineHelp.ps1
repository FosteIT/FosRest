<#
.SYNOPSIS
    Regenerates the FosRest.Engine module's Get-Help text from its cmdlets' doc comments.
.DESCRIPTION
    FosRest.Engine.PowerShell's cmdlets are written by hand, so their help file is kept beside the project
    (src/FosRest.Engine.PowerShell/en-US/) and copied into the module by its build - it can't be written during that
    build, since fosrest itself builds on FosRest.Engine. Run this after changing a cmdlet or its doc comments; the
    generator tests fail while the file is out of date.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
& dotnet build (Join-Path $root 'src/FosRest.Generator.Cli') -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Building fosrest failed.' }
& dotnet build (Join-Path $root 'src/FosRest.Engine.PowerShell') -c Release -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Building FosRest.Engine.PowerShell failed.' }

$fosrest = Join-Path $root 'src/FosRest.Generator.Cli/bin/Release/net10.0/fosrest.exe'
$assembly = Join-Path $root 'src/FosRest.Engine.PowerShell/bin/Release/net10.0/FosRest.Engine.PowerShell.dll'
& $fosrest help-file $assembly --out (Join-Path $root 'src/FosRest.Engine.PowerShell/en-US')
if ($LASTEXITCODE -ne 0) { throw 'fosrest help-file failed.' }

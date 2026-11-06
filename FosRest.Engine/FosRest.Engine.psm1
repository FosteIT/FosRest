#  FosRest.Engine PowerShell Module
#  Module Name: FosRest.Engine.psm1
#  Module Version: 0.1.0
try {
    $root = Split-Path -Parent $MyInvocation.MyCommand.Definition

    Get-ChildItem "$root/Private" -Recurse -Filter "*.ps1" | ForEach-Object { . ([System.IO.Path]::GetFullPath($_)) }

    $sysfuncs   = Get-ChildItem Function:
    $sysaliases = Get-ChildItem Alias:

    Get-ChildItem "$root/Public" -Recurse -Filter "*.ps1" | ForEach-Object { . ([System.IO.Path]::GetFullPath($_)) }

    $funcs   = Get-ChildItem Function: | Where-Object { $sysfuncs   -notcontains $_ }
    $aliases = Get-ChildItem Alias:    | Where-Object { $sysaliases -notcontains $_ }

    if ($funcs) {
        if ($aliases) {
            Export-ModuleMember -Function ($funcs.Name) -Alias $aliases.Name
        }
        else {
            Export-ModuleMember -Function ($funcs.Name)
        }
    }
}
catch {
    throw ("Failed to load the FosRest.Engine module. $_")
}
finally {
    Remove-Variable -Name 'root', 'sysfuncs', 'sysaliases', 'funcs', 'aliases' -ErrorAction SilentlyContinue
}

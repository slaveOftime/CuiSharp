<#
.SYNOPSIS
    Applies the repository's .editorconfig to every C# file: the solution, the samples, the tools.

.DESCRIPTION
    `dotnet format CuiSharp.slnx` covers the solution only. The samples in samples/*.cs and the
    tools in tools/*.cs are their own file-based projects, so the solution run never sees them;
    this is the one command that covers all three, with the same workspace arguments CI uses.

    A style fix can leave a new fixable diagnostic behind (an explicit type becomes a `var` that
    another rule then wants written differently), so a workspace is formatted until it verifies
    clean, at most a few rounds, and the script fails if it never does.

    Pass -Verify to check instead of writing: it reports the files that would change and exits
    non-zero, which is the review gate.

.EXAMPLE
    pwsh tools/format.ps1
    pwsh tools/format.ps1 -Verify
#>
[CmdletBinding()]
param(
    [switch] $Verify
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root

function Invoke-DotnetFormat([string] $Path, [switch] $Check) {
    $arguments = @('format', $Path, '--verbosity', 'quiet')
    if ($Check) { $arguments += '--verify-no-changes' }
    & dotnet @arguments
    return $LASTEXITCODE
}

function Format-Workspace([string] $Path) {
    if ($Verify) {
        Write-Host "format: $Path"
        if ((Invoke-DotnetFormat $Path -Check) -ne 0) {
            throw "$Path is not formatted: run pwsh tools/format.ps1"
        }

        return
    }

    # Three rounds is more than a style fix has ever needed; the loop exists so a fix that opens a
    # second one converges instead of leaving the tree dirty.
    for ($round = 1; $round -le 3; $round++) {
        Write-Host "format: $Path (round $round)"
        if ((Invoke-DotnetFormat $Path) -ne 0) { throw "dotnet format failed for $Path" }
        if ((Invoke-DotnetFormat $Path -Check) -eq 0) { return }
    }

    throw "$Path still differs after 3 rounds: run dotnet format $Path to see what changes"
}

try {
    Format-Workspace 'CuiSharp.slnx'

    # Every file-based sample and tool, discovered rather than listed, so a new one is covered by
    # default. The gallery is a project and formats with the solution.
    foreach ($sample in Get-ChildItem (Join-Path $root 'samples') -Filter '*.cs' | Sort-Object Name) {
        Format-Workspace ('samples/' + $sample.Name)
    }

    foreach ($tool in Get-ChildItem (Join-Path $root 'tools') -Filter '*.cs' | Sort-Object Name) {
        Format-Workspace ('tools/' + $tool.Name)
    }

    Write-Host $(if ($Verify) { 'format: clean' } else { 'format: done' })
}
finally {
    Pop-Location
}

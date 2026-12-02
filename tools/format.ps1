<#
.SYNOPSIS
    Applies the repository's .editorconfig to every C# file: the solution, the samples, the tools.

.DESCRIPTION
    `dotnet format CuiSharp.slnx` covers the solution only. The samples in samples/*.cs and the
    tools in tools/*.cs are their own file-based projects, so the solution run never sees them;
    this is the one command that covers all three, with the same workspace arguments CI uses.

    Each workspace is formatted until it verifies clean, at most a few rounds: a style fix can
    leave a new fixable diagnostic behind (an explicit type becomes a `var` that another rule
    then wants written differently), and the loop exists so a fix that opens a second one
    converges instead of leaving the tree dirty. Workspaces are independent, so they run
    concurrently, which keeps the whole sweep near the cost of its slowest member — the
    solution — instead of the sum.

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

# Every file-based sample and tool, discovered rather than listed, so a new one is covered by
# default. The gallery is a project and formats with the solution.
$samples = Get-ChildItem (Join-Path $root 'samples') -Filter '*.cs' | Sort-Object Name |
    ForEach-Object { 'samples/' + $_.Name }
$tools = Get-ChildItem (Join-Path $root 'tools') -Filter '*.cs' | Sort-Object Name |
    ForEach-Object { 'tools/' + $_.Name }
$workspaces = @('CuiSharp.slnx') + @($samples) + @($tools)

# One workspace at a time per worker: concurrent `dotnet format` invocations on the same
# directory would contend for its obj folder, and the point of the throttle is only to keep
# the machine busy, not to oversubscribe it.
$results = $workspaces | ForEach-Object -ThrottleLimit 4 -Parallel {
    $verify = $using:Verify
    $workspace = $_

    function Invoke-Format([string[]] $Arguments) {
        & dotnet format @Arguments 2>&1 | Out-Null
        return $LASTEXITCODE
    }

    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    if ($verify) {
        if ((Invoke-Format @($workspace, '--verify-no-changes')) -ne 0) {
            return "dirty: $workspace"
        }
        return "clean: $workspace ($([int]$sw.Elapsed.TotalSeconds) s)"
    }

    # Three rounds is more than a style fix has ever needed; the loop exists so a fix that opens a
    # second one converges instead of leaving the workspace dirty.
    if ((Invoke-Format @($workspace, '--verify-no-changes')) -eq 0) {
        return "clean: $workspace ($([int]$sw.Elapsed.TotalSeconds) s)"
    }
    for ($round = 1; $round -le 3; $round++) {
        if ((Invoke-Format @($workspace)) -ne 0) { return "error: dotnet format failed for $workspace" }
        if ((Invoke-Format @($workspace, '--verify-no-changes')) -eq 0) {
            return "fixed: $workspace ($([int]$sw.Elapsed.TotalSeconds) s, $round round(s))"
        }
    }
    return "error: $workspace still differs after 3 rounds; run dotnet format $workspace to see what changes"
}

$failed = $false
foreach ($line in $results) {
    if ($line.StartsWith('error') -or $line.StartsWith('dirty')) { $failed = $true }
    Write-Host "format: $line"
}
if ($failed) { exit 1 }
Write-Host $(if ($Verify) { 'format: clean' } else { 'format: done' })

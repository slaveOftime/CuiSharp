<#
.SYNOPSIS
    Regenerates the binding from the CUI headers and verifies the result.

.DESCRIPTION
    The three steps that must always happen together after a CUI submodule bump:

      1. build the native library (cui.dll / cui.lib) from the submodule
      2. regenerate every *.g.cs file and bindings/api.json from the headers
      3. build and test, which pins the struct layout against libclang

    Pass -NoNative to skip step 1 when the native artifacts are already current,
    -NoDiff to fail if regeneration changed anything (what CI runs), and -NoTest to
    stop after the build when the suite is run elsewhere (it needs the native library).
    -Plan reports field changes and unresolved bindings without rebuilding native,
    building the solution, or replacing any generated files.

.EXAMPLE
    pwsh tools/regen.ps1
    pwsh tools/regen.ps1 -NoDiff
#>
[CmdletBinding()]
param(
    [switch] $NoNative,
    [switch] $NoDiff,
    [switch] $NoTest,
    [switch] $Plan
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    if ($Plan) {
        & dotnet run (Join-Path $root 'tools/bindgen.cs') -- --plan
        exit $LASTEXITCODE
    }
    if (-not $NoNative) {
        if ($IsWindows) {
            & pwsh -File (Join-Path $root 'native/build-native.ps1')
        } else {
            & bash (Join-Path $root 'native/build-native.sh')
        }
        if ($LASTEXITCODE -ne 0) { throw 'native build failed' }
    }

    # The folder is self-contained: it is the whole of what an app needs, and nothing in it points
    # outside itself. Two of its pages are CUI's own — a submodule file cannot be moved out of the
    # submodule, so those are copied on every run, with a header naming where they came from.
    $bundle = Join-Path $root 'skills/cui-dotnet'

    $staged = @(
        @{ From = 'native/CUI/docs/components.md'; To = 'widgets.md' }
        @{ From = 'native/CUI/docs/components-more.md'; To = 'widgets-more.md' }
        # Linked from the widget pages as `chart-navigation.md`; staged so no page in the folder
        # points at a file the folder does not carry.
        @{ From = 'native/CUI/docs/chart-navigation.md'; To = 'chart-navigation.md' }
    )

    function Copy-Bundled {
        foreach ($doc in $staged) {
            $source = Join-Path $root $doc.From
            if (-not (Test-Path $source)) { throw "bundle: missing $($doc.From)" }
            # LF, not [Environment]::NewLine: the repo declares eol=lf, so the
            # committed bytes and a fresh checkout are LF, and a CRLF here would
            # make the -NoDiff gate see churn on every CI run while the Windows
            # working tree (autocrlf) hides it.
            $header = "<!-- Copied from $($doc.From) by tools/regen.ps1. Do not edit: change the source and rerun.`n`nScreenshots are dropped: their 215 files and 28 MB stay in the CUI submodule, and a page that linked to them would not resolve inside this folder. -->" + "`n`n"
            $text = (Get-Content -Raw -Path $source).Replace("`r`n", "`n").TrimEnd() + "`n"

            # The pictures are the only thing in these pages that lives outside the folder: drop both
            # the `<picture>` markup and the plain `![alt](images/…)` form the pages also use.
            $text = [regex]::Replace($text, '<picture>.*?</picture>\s*', '')
            $text = [regex]::Replace($text, '<img[^>]*>\s*', '')
            $text = [regex]::Replace($text, '!\[[^\]]*\]\(images/[^)]*\)\s*', '')

            # The pages name each other as `components.md` / `components-more.md`, including
            # fragment links; here they are widgets.md / widgets-more.md. Links to CUI's other
            # documentation pages, which are not in this bundle, become plain text, and example
            # paths stay as code spans so nothing points outside the folder.
            $text = $text.Replace('](components-more.md', '](widgets-more.md').Replace('](components.md', '](widgets.md')
            $text = [regex]::Replace($text, '\[([^\]]+)\]\((?:integration|layout|apps)\.md(?:#[^)]*)?\)', '$1')
            $text = [regex]::Replace($text, '\[([^\]]+)\]\(\.\./examples/([^)]+)\)', '`examples/$2`')
            [System.IO.File]::WriteAllText((Join-Path $bundle $doc.To), $header + $text)
        }
    }

    $generated = @(
        'bindings/api.json'
        'bindings/docs-plan.json'   # the page grouping export-api renders the widget pages from
        'bindings/coverage.txt'
        'src/CuiSharp/Interop/Native.g.cs'
        'src/CuiSharp/Interop/Structs.g.cs'
        'src/CuiSharp/Rendering/DrawTypes.g.cs'
        'src/CuiSharp/Interop/Enums.g.cs'
        'src/CuiSharp/Interop/Constants.g.cs'
        'src/CuiSharp/Interop/Provenance.g.cs'
        'src/CuiSharp/Icons.g.cs'
        'src/CuiSharp.Tests/Abi.g.cs'
        'src/CuiSharp.Tests/OptionMappings.g.cs'
        'skills/cui-dotnet/llms.txt'
        # The managed-API catalog is generated too - by the exporter below, from the built
        # assembly - so a hand-edited or stale copy fails -NoDiff like stale code.
        'skills/cui-dotnet/api/catalog.json'
    ) + @($staged | ForEach-Object { 'skills/cui-dotnet/' + $_.To })

    function Get-GeneratedHash {
        $sb = [System.Text.StringBuilder]::new()
        # Discover UI outputs on each invocation, so adding/removing a generated
        # module also fails -NoDiff, not just changing already-known file bytes.
        $uiFiles = Get-ChildItem (Join-Path $root 'src/CuiSharp/Ui') -Filter '*.g.cs' |
            ForEach-Object { 'src/CuiSharp/Ui/' + $_.Name }
        # Generated documentation too, so a stale reference fails -NoDiff like stale code.
        $apiDocs = Join-Path $bundle 'api'
        $docFiles = if (Test-Path $apiDocs) {
            Get-ChildItem $apiDocs -Filter '*.md' | ForEach-Object { 'skills/cui-dotnet/api/' + $_.Name }
        } else { @() }
        $paths = @($generated) + @($uiFiles) + @($docFiles)
        foreach ($f in ($paths | Sort-Object -Unique)) {
            $path = Join-Path $root $f
            if (Test-Path $path) {
                [void]$sb.Append($f).Append(':').AppendLine(
                    (Get-FileHash -Path $path -Algorithm SHA256).Hash)
            } else {
                [void]$sb.Append($f).AppendLine(':missing')
            }
        }
        return $sb.ToString()
    }

    # Snapshotted before staging, so a copy that was edited by hand is a diff, not a silent repair.
    $before = Get-GeneratedHash
    Write-Host 'bindgen: reading headers'
    & dotnet run (Join-Path $root 'tools/bindgen.cs')
    if ($LASTEXITCODE -ne 0) { throw 'bindgen failed; resolve the diagnostics before rebuilding' }
    Copy-Bundled

    if ($NoDiff) {
        $after = Get-GeneratedHash
        if ($after -ne $before) {
            $beforeLines = $before -split "`n" | Where-Object { $_ }
            $afterLines  = $after  -split "`n" | Where-Object { $_ }
            $changed = Compare-Object $beforeLines $afterLines |
                ForEach-Object { $_.InputObject } | Sort-Object -Unique
            throw (@('bindgen output changed: the generated files were stale or the generator is not deterministic',
                     'files whose hash moved:') + $changed) -join "`n  "
        }
        Write-Host 'bindgen: no diff'
    }

    Write-Host 'bindgen: contract checks (isolated IR/config copies)'
    & dotnet run (Join-Path $root 'tools/bindgen.cs') -- --self-test
    if ($LASTEXITCODE -ne 0) { throw 'bindgen contract checks failed' }

    # The catalog is generated from the built library, not from the headers: build the core
    # first, export from it, and only then build the solution - so the tool's embedded
    # resource and the packed skills path see the catalog of the API that was just built.
    Write-Host 'export-api: build the core for the catalog'
    & dotnet build (Join-Path $root 'src/CuiSharp/CuiSharp.csproj') -c Release -warnaserror
    if ($LASTEXITCODE -ne 0) { throw 'core build for the API catalog failed' }

    Write-Host 'export-api: build testing and browser reference contracts'
    foreach ($project in 'CuiSharp.Testing', 'CuiSharp.Browser.Api') {
        & dotnet build (Join-Path $root "src/$project/$project.csproj") -c Release -warnaserror
        if ($LASTEXITCODE -ne 0) { throw "$project build for the API catalog failed" }
    }

    if ($NoDiff) {
        Write-Host 'export-api: --check'
        & dotnet run (Join-Path $root 'tools/export-api.cs') -- --check
        if ($LASTEXITCODE -ne 0) { throw 'api catalog or doc pages are stale: regenerate with `dotnet run tools/export-api.cs`' }
    } else {
        Write-Host 'export-api: write the catalog'
        & dotnet run (Join-Path $root 'tools/export-api.cs')
        if ($LASTEXITCODE -ne 0) { throw 'api catalog export failed' }
    }

    Write-Host 'build + test'
    & dotnet build (Join-Path $root 'CuiSharp.slnx') -c Release -warnaserror
    if ($LASTEXITCODE -ne 0) { throw 'build failed' }

    if ($NoTest) {
        Write-Host 'tests: skipped (-NoTest)'
        return
    }

    & dotnet test (Join-Path $root 'CuiSharp.slnx') -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'tests failed' }
}
finally {
    Pop-Location
}

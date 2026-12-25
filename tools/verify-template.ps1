<#
.SYNOPSIS
    Packs CuiSharp and the templates, generates an app from the package, and builds it.

.DESCRIPTION
    The template ships files that reference the published package, so the only honest
    check is the one a user performs: install the template, generate a solution, build
    it, test it, publish it. Nothing in the repository's own build does that, which is
    how a template can pin a version that predates the API it demonstrates.

    Steps:
      1. pack CuiSharp and CuiSharp.Templates into a temporary folder
      2. install the template, generate both cui-app variants, and point them at that folder
      3. build, test and drive both Todo sessions, and (unless -NoPublish) publish the default variant with NativeAOT;
         -Browser also publishes it for NetWasm and .NET WebAssembly
      4. generate cui-mini, run its named .cs file and check its button through the headless protocol,
         then drive the same .cs file through the built tool, and install the packed tool into an
         isolated --tool-path folder to check the command name it ships
      5. on Windows, observe the file-based app's native window and close it

    -Keep leaves the generated app and packages in place for inspection.

.EXAMPLE
    pwsh tools/verify-template.ps1
    pwsh tools/verify-template.ps1 -NoPublish -Keep
    pwsh tools/verify-template.ps1 -Browser
#>
[CmdletBinding()]
param(
    [switch] $NoPublish,
    [switch] $Browser,
    [switch] $Keep,
    [switch] $RequireBrowserSmoke,
    [string] $PackageDirectory,
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
# Deliberately failing analyzer probes inspect their exit codes below.
$PSNativeCommandUseErrorActionPreference = $false
$originalPackages = $env:NUGET_PACKAGES
$originalNodeReuse = $env:MSBUILDDISABLENODEREUSE
$originalBuildServer = $env:DOTNET_CLI_USE_MSBUILD_SERVER
$env:MSBUILDDISABLENODEREUSE = '1'
$env:DOTNET_CLI_USE_MSBUILD_SERVER = '0'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root

$work = Join-Path ([System.IO.Path]::GetTempPath()) ("cui-template-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
$packages = if ($PackageDirectory) { (Resolve-Path $PackageDirectory).Path } else { Join-Path $work 'packages' }
$app = Join-Path $work 'TodoApp'
$todoOnly = Join-Path $work 'OnlyTodos'
$miniApp = Join-Path $work 'mini'
$templateHive = @('--debug:custom-hive', (Join-Path $work 'template-hive'))
$elapsed = [System.Diagnostics.Stopwatch]::StartNew()

function Step([string] $text) { Write-Host "==> $text" -ForegroundColor Cyan }

# Runs the same headless-Chrome smoke check CI uses on a browser publish tree. Chrome and Python
# are optional on a developer machine, so skip with a clear reason when they are absent; when they
# are present a failing render fails the gate instead of only checking that index.html exists.
function Test-BrowserSite([string] $site) {
    if (-not (Get-Command python -ErrorAction SilentlyContinue)) {
        if ($RequireBrowserSmoke) { throw 'browser smoke requires python' }
        Write-Host "    browser smoke skipped for $site (python not found)" -ForegroundColor Yellow
        return
    }
    $websocket = Invoke-Tool 'python' @('-c', 'import websocket') 15
    if ($websocket.Code -ne 0) {
        if ($RequireBrowserSmoke) { throw 'browser smoke requires websocket-client' }
        Write-Host "    browser smoke skipped for $site (python websocket-client not installed)" -ForegroundColor Yellow
        return
    }
    $chromeCandidates = @()
    if ($env:CHROME_PATH) { $chromeCandidates += $env:CHROME_PATH }
    foreach ($name in 'chrome', 'chrome.exe') {
        $command = Get-Command $name -ErrorAction SilentlyContinue
        if ($command) { $chromeCandidates += $command.Source }
    }
    foreach ($base in @($env:ProgramFiles, ${env:ProgramFiles(x86)})) {
        if ($base) { $chromeCandidates += (Join-Path $base 'Google/Chrome/Application/chrome.exe') }
    }
    if (-not ($chromeCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1)) {
        if ($RequireBrowserSmoke) { throw 'browser smoke requires Chrome' }
        Write-Host "    browser smoke skipped for $site (Chrome not found)" -ForegroundColor Yellow
        return
    }
    foreach ($renderer in 'webgl2', '2d') {
        $run = Invoke-Tool 'python' @((Join-Path $root 'tools/test-browser-smoke.py'), $site, '--renderer', $renderer) 120
        if ($run.Code -ne 0) { throw "$site renderer $renderer failed: $($run.Err.Trim()) $($run.Out.Trim())" }
        Write-Host "    browser smoke passed: $site ($renderer): $($run.Out.Trim())"
    }
}

# Runs a tool and returns its output, strict UTF-8 on both streams: a check about bytes must not
# first be decoded through this console's code page. Every command the docs hand a reader goes
# through here, so a documented workflow that stops working fails this gate.
function Invoke-Tool {
    param(
        [string] $Exe,
        [string[]] $Arguments,
        [int] $TimeoutSeconds = 180,
        [hashtable] $Environment = @{},
        [string] $WorkingDirectory
    )

    $psi = [System.Diagnostics.ProcessStartInfo]::new($Exe)
    $psi.UseShellExecute = $false
    if ($WorkingDirectory) { $psi.WorkingDirectory = $WorkingDirectory }
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [System.Text.UTF8Encoding]::new($false, $true)
    $psi.StandardErrorEncoding = [System.Text.UTF8Encoding]::new($false, $true)
    foreach ($argument in $Arguments) { $psi.ArgumentList.Add($argument) }
    foreach ($key in $Environment.Keys) { $psi.Environment[$key] = $Environment[$key] }

    $process = [System.Diagnostics.Process]::Start($psi)
    try {
        # Drain both streams while it runs; neither pipe may block the child.
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
            throw "$Exe $($Arguments -join ' ') timed out after $TimeoutSeconds seconds"
        }

        # Surviving children can hold inherited pipes even after the parent exits.
        # Bound draining too, rather than letting successful process exit imply successful output.
        return @{
            Out  = $stdout.WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
            Err  = $stderr.WaitAsync([TimeSpan]::FromSeconds(10)).GetAwaiter().GetResult()
            Code = $process.ExitCode
        }
    }
    finally {
        if (-not $process.HasExited) { $process.Kill($true); $process.WaitForExit() }
        $process.Dispose()
    }
}

# Byte totals of the icon resources of a PE file: RT_ICON (3) pixel data and RT_GROUP_ICON (14)
# directory. A plain apphost with no ApplicationIcon has no resource directory at all, so both
# numbers being non-zero can only mean the .ico was embedded. Windows-only caller.
function Get-PeIconResourceBytes([string] $Path) {
    $b = [System.IO.File]::ReadAllBytes($Path)
    $pe = [System.BitConverter]::ToInt32($b, 0x3C)
    $sections = [System.BitConverter]::ToUInt16($b, $pe + 6)
    $optional = [System.BitConverter]::ToUInt16($b, $pe + 20)
    $rsrc = 0
    for ($i = 0; $i -lt $sections; $i++) {
        $s = $pe + 24 + $optional + 40 * $i
        if ([System.Text.Encoding]::ASCII.GetString($b, $s, 6) -eq '.rsrc') {
            $rsrc = [System.BitConverter]::ToUInt32($b, $s + 20)
        }
    }
    if ($rsrc -eq 0) { return @{ Group = 0; Images = 0 } }

    $group = 0; $images = 0
    $typeCount = [System.BitConverter]::ToUInt16($b, $rsrc + 14)
    for ($t = 0; $t -lt $typeCount; $t++) {
        $id = [System.BitConverter]::ToUInt32($b, $rsrc + 16 + 8 * $t) -band 0xFFFF
        if ($id -ne 3 -and $id -ne 14) { continue }
        $nameDir = $rsrc + ([System.BitConverter]::ToUInt32($b, $rsrc + 20 + 8 * $t) -band 0x7FFFFFFF)
        $nameCount = [System.BitConverter]::ToUInt16($b, $nameDir + 14)
        for ($n = 0; $n -lt $nameCount; $n++) {
            $langDir = $rsrc + ([System.BitConverter]::ToUInt32($b, $nameDir + 20 + 8 * $n) -band 0x7FFFFFFF)
            $langCount = [System.BitConverter]::ToUInt16($b, $langDir + 14)
            for ($l = 0; $l -lt $langCount; $l++) {
                $dataChild = [System.BitConverter]::ToUInt32($b, $langDir + 20 + 8 * $l)
                if ($dataChild -band 0x80000000) { continue }
                $size = [System.BitConverter]::ToUInt32($b, $rsrc + ($dataChild -band 0x7FFFFFFF) + 4)
                if ($id -eq 14) { $group += $size } else { $images += $size }
            }
        }
    }
    return @{ Group = $group; Images = $images }
}

try {
    New-Item -ItemType Directory -Path $packages -Force | Out-Null

    # Keep third-party packages in the caller's normal cache. A temporary cache was deleted while
    # repository obj/project.assets.json still referenced it, breaking the next build. The unique
    # verification version (or exact release packages below) provides the isolation we need.
    if ($PackageDirectory) {
        # Never let a cached nupkg with the same version substitute for this exact release.
        # No repository project is built in this mode, so deleting this cache cannot poison obj/.
        $env:NUGET_PACKAGES = Join-Path $work 'nuget'
    }
    elseif (-not $env:NUGET_PACKAGES) {
        $env:NUGET_PACKAGES = (& dotnet msbuild src/CuiSharp/CuiSharp.csproj -nologo -getProperty:NuGetPackageRoot | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or -not $env:NUGET_PACKAGES) { throw 'cannot resolve the package cache' }
    }

    # A version unique to this run: nuget.org already has the repository's version,
    # and the app must resolve the package built here or the check proves nothing.
    $packageVersion = (Select-String -Path Directory.Build.props -Pattern '<Version>([^<]+)</Version>').Matches[0].Groups[1].Value
    $version = if ($PackageDirectory) { $packageVersion } else { "$packageVersion-verify$((Get-Random -Maximum 99999))" }

    if (-not $PackageDirectory) {
        Step "packing CuiSharp $version and the templates"
        & dotnet pack src/CuiSharp/CuiSharp.csproj -c $Configuration -o $packages -p:Version=$version | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'packing CuiSharp failed' }
        & dotnet pack src/CuiSharp.Templates/CuiSharp.Templates.csproj -c $Configuration -o $packages -p:Version=$version | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'packing the templates failed' }
    }
    else {
        foreach ($id in 'CuiSharp','CuiSharp.Templates','CuiSharp.Tools') {
            if (-not (Test-Path (Join-Path $packages "$id.$version.nupkg"))) { throw "missing exact release package $id $version" }
        }
    }

    $templatePackage = Get-ChildItem (Join-Path $packages 'CuiSharp.Templates.*.nupkg') | Select-Object -First 1
    if (-not $templatePackage) { throw 'the template package is missing from the pack output' }

    Step "generating an app from $($templatePackage.Name)"
    # Do not replace (or uninstall) the developer's own copy of the template.
    & dotnet new install $templatePackage.FullName @templateHive | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'installing the template failed' }

    # Scaffolded at this build's version rather than the released default the template pins: every
    # later command, including `dotnet cui`, then restores the package this run just packed. That the
    # default tracks the release is TemplateVersionTests' job, not this gate's.
    & dotnet new cui-app -n TodoApp -o $app --CuiSharpVersion $version @templateHive | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'generating the app failed' }

    # A generated app has no NuGet.config; give it one that can see the local packages.
    @"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$packages" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
"@ | Set-Content (Join-Path $app 'NuGet.config')

    $solution = Join-Path $app 'TodoApp.slnx'
    $versionArg = "-p:CuiSharpVersion=$version"

    Step "building (CuiSharp $version)"
    & dotnet build $solution -c $Configuration -warnaserror $versionArg
    if ($LASTEXITCODE -ne 0) { throw 'the generated app does not build' }

    Step 'testing'
    & dotnet test $solution -c $Configuration --no-build $versionArg
    if ($LASTEXITCODE -ne 0) { throw 'the generated app has failing tests' }

    Step 'generating, building and testing the Todo-only variant'
    & dotnet new cui-app -n OnlyTodos -o $todoOnly --CuiSharpVersion $version --no-markets @templateHive | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'generating the Todo-only app failed' }
    $leftoverFiles = Get-ChildItem $todoOnly -Recurse -File | Where-Object { $_.Name -match 'Market|PriceFeed|PriceHistory' }
    $leftoverDocs = Get-ChildItem $todoOnly -File -Filter '*.md' | Select-String -Pattern 'Markets'
    if ($leftoverFiles -or $leftoverDocs) { throw '--no-markets left Markets files or documentation behind' }

    Copy-Item (Join-Path $app 'NuGet.config') (Join-Path $todoOnly 'NuGet.config')
    $todoSolution = Join-Path $todoOnly 'OnlyTodos.slnx'
    & dotnet build $todoSolution -c $Configuration -warnaserror $versionArg
    if ($LASTEXITCODE -ne 0) { throw 'the generated Todo-only app does not build' }
    & dotnet test $todoSolution -c $Configuration --no-build $versionArg
    if ($LASTEXITCODE -ne 0) { throw 'the generated Todo-only app has failing tests' }

    if (-not $NoPublish) {
        # The host's own RID, so this gate says something on Linux and macOS too: the
        # package's archive for that RID is what links, and a Windows-only run cannot
        # see an x11 or a Cocoa linker argument going wrong.
        # PowerShell may be emulated on ARM64; the SDK's RID is what NuGet and our targets use.
        $rid = (& dotnet msbuild src/CuiSharp/CuiSharp.csproj -nologo -getProperty:NETCoreSdkRuntimeIdentifier | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or $rid -notmatch '^(win|linux|osx)-(x64|arm64)$') {
            throw "could not determine the .NET SDK's native RID: $rid"
        }
        $exeName = if ($IsWindows) { 'TodoApp.exe' } else { 'TodoApp' }

        Step "publishing a NativeAOT single file ($rid)"
        & dotnet publish (Join-Path $app 'TodoApp/TodoApp.csproj') -c $Configuration -r $rid $versionArg
        if ($LASTEXITCODE -ne 0) { throw 'the generated app does not publish' }

        $published = Join-Path $app "TodoApp/bin/Release/net10.0/$rid/publish"
        $exe = Join-Path $published $exeName
        if (-not (Test-Path $exe)) { throw "expected $exe" }
        $size = (Get-Item $exe).Length
        Write-Host ("    publish size: {0:N0} B" -f $size)

        # "One file" is the promise, so the shared library that shipped in the package
        # must not be sitting next to the executable that linked it in.
        foreach ($stray in 'cui.dll', 'cui.lib', 'libcui.so', 'libcui.dylib', 'libcui.a') {
            if (Test-Path (Join-Path $published $stray)) {
                throw "the AOT publish left $stray beside the executable"
            }
        }
        Write-Host '    no native library left beside the executable' -ForegroundColor Green

        # The template ships an .ico and ApplicationIcon wires it into the apphost; that is how a
        # user changes the app's icon, so a generated app must actually carry the resource.
        if ($IsWindows) {
            $icon = Get-PeIconResourceBytes (Join-Path $app "TodoApp/bin/$Configuration/net10.0/$rid/publish/$exeName")
            if ($icon.Group -eq 0 -or $icon.Images -lt 20000) {
                throw "the published TodoApp embeds no application icon (RT_GROUP_ICON $($icon.Group) B, RT_ICON $($icon.Images) B)"
            }
            Write-Host ("    application icon embedded: RT_ICON {0:N0} B" -f $icon.Images) -ForegroundColor Green
        }

        if ($Browser) {
            if (-not (Test-Path (Join-Path $root 'artifacts/wasm/cui.a'))) {
                throw 'browser verification needs artifacts/wasm/cui.a; run pwsh tools/build-cui-wasm.ps1 first'
            }

            $project = Join-Path $app 'TodoApp/TodoApp.csproj'
            $netWasm = Join-Path $work 'netwasm'
            $wasm = Join-Path $work 'wasm'

            Step 'publishing the generated app for NetWasm and .NET WebAssembly'
            & dotnet publish $project -c $Configuration -p:CuiTarget=netwasm -o $netWasm $versionArg
            if ($LASTEXITCODE -ne 0) { throw 'the generated app does not publish for netwasm' }
            if (-not (Test-Path (Join-Path $netWasm 'index.html')) -or
                -not (Get-ChildItem (Join-Path $netWasm 'browser') -Filter '*.wasm' -ErrorAction SilentlyContinue)) {
                throw 'the NetWasm publish did not produce index.html and browser/*.wasm'
            }

            & dotnet publish $project -c $Configuration -p:CuiTarget=wasm -o $wasm $versionArg
            if ($LASTEXITCODE -ne 0) { throw 'the generated app does not publish for wasm' }
            if (-not (Test-Path (Join-Path $wasm 'wwwroot/index.html'))) {
                throw 'the WebAssembly publish did not produce wwwroot/index.html'
            }

            Write-Host '    NetWasm and WebAssembly publish trees are present' -ForegroundColor Green
            Test-BrowserSite $netWasm
            Test-BrowserSite (Join-Path $wasm 'wwwroot')
        }
    }

    # The analyzers ship inside the package, and a package's analyzers are what an app
    # actually gets. Prove it: one discarded scope has to fail the generated app's build.
    Step 'checking that the package delivers the analyzers'
    $page = Join-Path $app 'TodoApp/TodoPageBridge.cs'
    Set-Content -Path $page -Encoding utf8 -Value @'
using CuiSharp;

namespace TodoApp;

internal static class AnalyzerProbe
{
    public static void Draw(Ui ui)
    {
        ui.Card(new Card());
    }
}
'@
    $analysisOutput = (& dotnet build $solution -c $Configuration $versionArg 2>&1 | Out-String)
    $analyzed = $LASTEXITCODE -ne 0 -and $analysisOutput -match '\bCUI002\b'
    Remove-Item $page -Force
    if (-not $analyzed) { throw "the package did not diagnose the discarded scope with CUI002: $analysisOutput" }
    Write-Host '    CUI002 fired inside the generated app' -ForegroundColor Green

    # `dotnet cui` has to work on the app a person just generated, with no code added: the
    # framework serves the headless protocol, so the tool drives the app itself.
    Step 'driving the generated app with dotnet cui'
    # .exe only on Windows: the apphost on Linux and macOS carries no extension,
    # and a path that does not exist would send the launch after a rebuild that
    # cannot produce it.
    $toolName = if ($IsWindows) { 'CuiSharp.Tools.exe' } else { 'CuiSharp.Tools' }
    $cui = Join-Path $PSScriptRoot ("../src/CuiSharp.Tools/bin/Release/net10.0/$toolName")
    if ($PackageDirectory) {
        $bootstrap = Join-Path $work 'bootstrap-tool'
        & dotnet tool install CuiSharp.Tools --version $version --tool-path $bootstrap --add-source $packages | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'installing exact release tool failed' }
        $cui = Join-Path $bootstrap $(if ($IsWindows) { 'dotnet-cui.exe' } else { 'dotnet-cui' })
    }
    elseif (-not (Test-Path $cui)) {
        & dotnet build (Join-Path $PSScriptRoot '../src/CuiSharp.Tools/CuiSharp.Tools.csproj') -c Release | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'building the tool failed' }
    }
    # Read the tool's stdout as UTF-8, explicitly: a native command's output is otherwise decoded
    # with this console's code page, and the check below is about the tool's bytes, not about pwsh.
    $psi = [System.Diagnostics.ProcessStartInfo]::new($cui)
    # The successful JIT build above is still present after the intentionally failing probe;
    # do not restore/rebuild it a third time just to read its already-tested frame.
    foreach ($argument in @('tree', '--project', (Join-Path $app 'TodoApp'), '--no-build', '--frames', '2')) { $psi.ArgumentList.Add($argument) }
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.UseShellExecute = $false
    # strict: a byte that is not UTF-8 raises instead of becoming a replacement character
    $psi.StandardOutputEncoding = [System.Text.UTF8Encoding]::new($false, $true)
    $tool = [System.Diagnostics.Process]::Start($psi)
    try {
        # Drain stderr concurrently too; a failed restore/launch must not fill its pipe and hang.
        $stdout = $tool.StandardOutput.ReadToEndAsync()
        $stderr = $tool.StandardError.ReadToEndAsync()
        if (-not $tool.WaitForExit(60000)) { throw 'dotnet cui tree timed out after 60 seconds' }
        $tree = $stdout.GetAwaiter().GetResult()
        $errors = $stderr.GetAwaiter().GetResult()
        if ($tool.ExitCode -ne 0) { throw "dotnet cui tree failed: $errors" }
    }
    finally {
        if (-not $tool.HasExited) { $tool.Kill($true); $tool.WaitForExit() }
        $tool.Dispose()
    }
    if ($tree -notmatch 'Frame') { throw "dotnet cui tree printed no tree: $tree" }

    # The footer's label has a middle dot in it, and a tool that wrote its own code page would lose
    # it — that is the first thing an agent reading a frame would hit.
    if ($tree.Contains([char]0x00B7)) { Write-Host '    labels round-trip as UTF-8' -ForegroundColor Green }
    else { Write-Host '    no non-ASCII label in the tree; UTF-8 round trip not checked' }

    $lines = ($tree -split "`n" | Select-Object -Skip 1 -First 4 | ForEach-Object { $_.Trim() })
    Write-Host ('    ' + ($lines -join ' / ')) -ForegroundColor Green

    # The tree is only half of what the guide promises; a click has to move the app. A tab is the
    # cheapest state change that shows up in the frame that answers, and the header regions are
    # named, so a page's controls must nest under one of them rather than under a sibling widget.
    Step 'clicking the generated app headlessly'
    $clicked = Invoke-Tool $cui @('click', 'Tab "Markets"', '--project', (Join-Path $app 'TodoApp'), '--no-build', '--frames', '2') 120
    if ($clicked.Code -ne 0) { throw "dotnet cui click failed: $($clicked.Err)" }
    if ($clicked.Out -notmatch 'Heading "Markets"') {
        throw "clicking the Markets tab printed no Markets frame: $($clicked.Out)"
    }
    if ($tree -notmatch 'Row "header"' -or $tree -notmatch 'Column "page"') {
        throw "the generated shell lost its named regions, so the tree cannot say where a control lives: $tree"
    }
    Write-Host '    a click changed the frame, and each shell region nests its own controls' -ForegroundColor Green

    # The packaged command must be `dotnet-cui`: `dotnet cui <verb>` works by the dotnet CLI
    # running a program named dotnet-cui, so a pack that ships `cui` leaves the documented verb
    # unresolved. Isolated: a local pack, an install into $work, and a PATH prepend that is
    # undone right after — nothing global is touched.
    Step 'checking the installed tool package'
    if (-not $PackageDirectory) {
        & dotnet pack (Join-Path $PSScriptRoot '../src/CuiSharp.Tools/CuiSharp.Tools.csproj') -c $Configuration -o $packages -p:Version=$version | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'packing CuiSharp.Tools failed' }
    }
    $toolPath = Join-Path $work 'installed-tool'
    & dotnet tool install CuiSharp.Tools --version $version --tool-path $toolPath --add-source $packages | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'installing CuiSharp.Tools into the isolated tool path failed' }
    $shimName = if ($IsWindows) { 'dotnet-cui.exe' } else { 'dotnet-cui' }
    $shim = Join-Path $toolPath $shimName
    if (-not (Test-Path $shim)) {
        throw "the installed tool must ship a $shimName command; found: $((Get-ChildItem $toolPath).Name -join ', ')"
    }
    $shimHelp = (& $shim --help | Out-String)
    # The usage screen is generated from the grammar, so the check is the shape it always has:
    # a usage line and the verbs, not a sentence somebody remembered to keep in step.
    if ($LASTEXITCODE -ne 0 -or $shimHelp -notmatch 'Usage:' -or $shimHelp -notmatch 'docs') {
        throw "the installed command did not print its usage: $shimHelp"
    }
    $savedPath = $env:PATH
    try {
        $env:PATH = "$toolPath$([System.IO.Path]::PathSeparator)$savedPath"
        $dispatchHelp = (& dotnet cui --help | Out-String)
        if ($LASTEXITCODE -ne 0 -or $dispatchHelp -notmatch 'Usage:' -or $dispatchHelp -notmatch 'docs') {
            throw "dotnet cui did not dispatch to the installed tool: $dispatchHelp"
        }

        # Run the README's flow against both generated solutions, using their shipped scripts.
        foreach ($name in 'TodoApp', 'OnlyTodos') {
            Step "running the documented Todo session ($name)"
            $session = Invoke-Tool 'dotnet' @('cui', 'session', '-p', $name, '--script', 'todo.steps.txt') -WorkingDirectory (Join-Path $work $name)
            if ($session.Code -ne 0) { throw "the Todo session failed: $($session.Err)" }
            # Click/type/key also print plain trees; inspect only the two explicit tree details replies.
            $details = @($session.Out -csplit '(?m)(?=^Frame(?: role=frame)?\r?$)' |
                Where-Object { $_.StartsWith('Frame role=frame', [StringComparison]::Ordinal) })
            if ($details.Count -ne 2 -or
                $details[0] -cnotmatch 'Input "todo-title" role=textbox id=draft value="Milk"' -or
                $details[0] -cmatch 'Checkbox "Milk"' -or
                $details[1] -cnotmatch 'Input "todo-title" role=textbox id=draft value=""' -or
                $details[1] -cnotmatch 'Checkbox "Milk" role=checkbox') {
                throw "the Todo session did not show a draft becoming a list item: $($session.Out)"
            }
            if ($name -eq 'OnlyTodos' -and $session.Out -match 'Tab "Markets"|Tabs "pages"') {
                throw '--no-markets left page navigation in the Todo-only shell'
            }
            Write-Host '    Enter added Milk to the recorded list and cleared the draft' -ForegroundColor Green
        }

        # The offline catalog must be inside the packed tool, not just beside the repo's source.
        # Run from the package scratch folder, which has no app project and no cui.dll, then read
        # the installed tool's JSON answer as strict UTF-8.
        $catalogPsi = [System.Diagnostics.ProcessStartInfo]::new('dotnet')
        $catalogPsi.WorkingDirectory = $work
        foreach ($argument in @('cui', 'api', 'ChartOpts', '--json')) { $catalogPsi.ArgumentList.Add($argument) }
        $catalogPsi.UseShellExecute = $false
        $catalogPsi.RedirectStandardOutput = $true
        $catalogPsi.RedirectStandardError = $true
        $catalogPsi.StandardOutputEncoding = [System.Text.UTF8Encoding]::new($false, $true)
        $catalogPsi.StandardErrorEncoding = [System.Text.UTF8Encoding]::new($false, $true)
        $catalog = [System.Diagnostics.Process]::Start($catalogPsi)
        try {
            $catalogOut = $catalog.StandardOutput.ReadToEndAsync()
            $catalogErr = $catalog.StandardError.ReadToEndAsync()
            if (-not $catalog.WaitForExit(60000)) { throw 'installed dotnet cui api timed out' }
            $json = $catalogOut.GetAwaiter().GetResult()
            $errors = $catalogErr.GetAwaiter().GetResult()
            if ($catalog.ExitCode -ne 0) { throw "installed dotnet cui api failed: $errors" }
            $answer = $json | ConvertFrom-Json
            if ($answer.match -ne 'exact' -or $answer.term -ne 'ChartOpts' -or
                -not ($answer.lines -match 'public .* MaxPoints')) {
                throw "installed dotnet cui api returned no ChartOpts declaration: $json"
            }
        }
        finally {
            if (-not $catalog.HasExited) { $catalog.Kill($true); $catalog.WaitForExit() }
            $catalog.Dispose()
        }

        # And the documentation has to be inside the tool as well, not just beside the repository.
        # An agent that installs the tool reads the guide from it in a directory that holds no
        # project; `docs read testing` is the page it is pointed at first, so this asks for it and
        # requires the rules of that page back.
        $docsPsi = [System.Diagnostics.ProcessStartInfo]::new('dotnet')
        $docsPsi.WorkingDirectory = $work
        foreach ($argument in @('cui', 'docs', 'read', 'testing')) { $docsPsi.ArgumentList.Add($argument) }
        $docsPsi.UseShellExecute = $false
        $docsPsi.RedirectStandardOutput = $true
        $docsPsi.RedirectStandardError = $true
        $docsPsi.StandardOutputEncoding = [System.Text.UTF8Encoding]::new($false, $true)
        $docsPsi.StandardErrorEncoding = [System.Text.UTF8Encoding]::new($false, $true)
        $docs = [System.Diagnostics.Process]::Start($docsPsi)
        try {
            $docsOut = $docs.StandardOutput.ReadToEndAsync()
            $docsErr = $docs.StandardError.ReadToEndAsync()
            if (-not $docs.WaitForExit(60000)) { throw 'installed dotnet cui docs timed out' }
            $page = $docsOut.GetAwaiter().GetResult()
            $errors = $docsErr.GetAwaiter().GetResult()
            if ($docs.ExitCode -ne 0) { throw "installed dotnet cui docs failed: $errors" }
            if ($page -notmatch 'Topic: testing' -or $page -notmatch 'TestApp\.Start') {
                throw "installed dotnet cui docs returned no testing topic: $page"
            }
        }
        finally {
            if (-not $docs.HasExited) { $docs.Kill($true); $docs.WaitForExit() }
            $docs.Dispose()
        }
    } finally { $env:PATH = $savedPath }
    Write-Host "    $shimName installed, and dotnet cui resolves through it, offline api and docs included" -ForegroundColor Green

    Step 'generating and running a file-based app'
    $defaultMini = Join-Path $work 'demo1'
    & dotnet new cui-mini -o $defaultMini @templateHive | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'generating the default mini app failed' }
    $defaultFiles = @(Get-ChildItem $defaultMini -Recurse -File | Sort-Object Name)
    if ($defaultFiles.Count -ne 2 -or ($defaultFiles.Name -join ',') -cne 'demo1.cs,demo1.ico' -or
        (Get-Content (Join-Path $defaultMini 'demo1.cs') -First 1) -cne "#:sdk CuiSharp@$packageVersion") {
        throw "dotnet new cui-mini -o demo1 must generate only demo1.cs and demo1.ico, with #:sdk CuiSharp@$packageVersion"
    }
    # An explicit -n also names the file and gives the native window a unique title.
    # Keep the fixture unique without pushing NetWasm's native tool paths over MAX_PATH:
    # the Windows runner's runfile/hash/runtime-logs path was 261 characters with a full GUID.
    $miniName = 'CuiMini' + [guid]::NewGuid().ToString('N').Substring(0, 12)
    $miniFile = "$miniName.cs"
    & dotnet new cui-mini -n $miniName -o $miniApp --CuiSharpVersion $version @templateHive | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'generating the mini app failed' }
    $generated = @(Get-ChildItem $miniApp -Recurse -File)
    if ($generated.Count -ne 2 -or -not ($generated.Name -ccontains $miniFile) -or
        -not ($generated.Name -ccontains "$miniName.ico")) {
        throw "cui-mini must generate exactly $miniFile and $miniName.ico; found: $($generated.Name -join ', ')"
    }
    # A file-based app is one source file even when it sits in a folder full of other projects:
    # unrelated nested resources must not be pulled into the build by default item globs.
    $unrelated = Join-Path $miniApp 'unrelated'
    New-Item -ItemType Directory -Path $unrelated -Force | Out-Null
    Set-Content -Path (Join-Path $unrelated 'View.resx') -Value '<root />' -Encoding utf8
    # Deterministic non-ASCII label: the tool's strict UTF-8 decoder below must observe these
    # exact characters; this check never silently skips because a sample page happened to be ASCII.
    $miniPath = Join-Path $miniApp $miniFile
    $miniSource = [System.IO.File]::ReadAllText($miniPath)
    if (($miniSource -split '\r?\n', 2)[0] -cne "#:sdk CuiSharp@$version") {
        throw "cui-mini did not pin the package under test ($version): $miniPath"
    }
    $asciiHeading = "ui.Heading(Title, 1);"
    if (-not $miniSource.Contains($asciiHeading, [StringComparison]::Ordinal)) {
        throw "the generated mini no longer contains the expected heading: $miniPath"
    }
    $miniSource = $miniSource.Replace($asciiHeading, 'ui.Heading("保存", 1);')
    [System.IO.File]::WriteAllText($miniPath, $miniSource, [System.Text.UTF8Encoding]::new($false))

    Copy-Item (Join-Path $app 'NuGet.config') (Join-Path $miniApp 'NuGet.config')

    $psi = [System.Diagnostics.ProcessStartInfo]::new('dotnet')
    $psi.WorkingDirectory = $miniApp
    foreach ($argument in @('run', $miniFile, '--no-launch-profile')) { $psi.ArgumentList.Add($argument) }
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [System.Text.UTF8Encoding]::new($false, $true)
    $psi.Environment['CUISHARP_HEADLESS'] = '1'
    $mini = [System.Diagnostics.Process]::Start($psi)
    try {
        # Drain both streams while building/restoring; neither pipe may block the child.
        $stdout = $mini.StandardOutput.ReadToEndAsync()
        $stderr = $mini.StandardError.ReadToEndAsync()
        $mini.StandardInput.WriteLine("tree`nclick Increment`ntree details`nclick Increment`nwaittext 10 Clicked 1 times`ntree details`nquit")
        $mini.StandardInput.Close()
        if (-not $mini.WaitForExit(180000)) { throw "dotnet run $miniFile timed out" }
        $output = $stdout.GetAwaiter().GetResult()
        $errors = $stderr.GetAwaiter().GetResult()
        if ($mini.ExitCode -ne 0) { throw "dotnet run $miniFile failed: $errors $output" }
        if ($output -notmatch 'CUI-READY 480 320' -or $output -match 'CUI-ERR' -or
            ([regex]::Matches($output, 'CUI-OK ').Count -ne 7) -or
            $output -cnotmatch '(?m)^ +Button "Increment" role=button\r?\n +Button "Cancel" role=button state=enabled\r?\n +Text "Clicked 0 times"' -or
            $output -cnotmatch '(?m)^ +Button "Increment" role=button state=enabled\r?\n +Text "Clicked 1 times"') {
            throw "the file-based app did not disable Increment while waiting and re-enable it after one increment: $output"
        }
        Write-Host "    $miniFile disabled Increment while waiting, then re-enabled it with the count at 1" -ForegroundColor Green
    }
    finally {
        if (-not $mini.HasExited) { $mini.Kill($true); $mini.WaitForExit() }
        $mini.Dispose()
    }

    # The template's other promise: `dotnet cui` drives that same file with no csproj anywhere.
    # Run the two commands from the generated file's header against the same process.
    Step 'running the documented Mini session'
    Set-Content (Join-Path $miniApp 'steps.txt') -Value @('click Increment', 'waittext 10 Clicked 1 times')
    $miniEnv = @{ PATH = "$toolPath$([System.IO.Path]::PathSeparator)$env:PATH" }
    $fileSession = Invoke-Tool 'dotnet' @('cui', 'session', '-p', $miniFile, '--script', 'steps.txt') 300 $miniEnv $miniApp
    if ($fileSession.Code -ne 0) { throw "dotnet cui session on $miniFile failed: $($fileSession.Err)" }
    $frames = @($fileSession.Out -csplit '(?m)(?=^Frame\r?$)' | Where-Object { $_.StartsWith('Frame', [StringComparison]::Ordinal) })
    if ($frames.Count -ne 2 -or $frames[0] -notmatch 'Clicked 0 times' -or
        $frames[1] -notmatch 'Clicked 1 times' -or -not $frames[1].Contains('保存')) {
        throw "the installed dotnet cui did not show the delayed count and Unicode label: $($fileSession.Out)"
    }
    Write-Host "    installed dotnet cui drove $miniFile from count 0 to 1; Unicode label round-tripped" -ForegroundColor Green

    # Redirected diagnostics are UTF-8 too. A non-existent filename that itself contains
    # non-ASCII text checks stderr independently from the successful Unicode tree payload.
    $badToolInfo = [System.Diagnostics.ProcessStartInfo]::new('dotnet')
    $badToolInfo.WorkingDirectory = $miniApp
    foreach ($argument in @('cui', 'tree', '--project', '不存在.cs')) { $badToolInfo.ArgumentList.Add($argument) }
    $badToolInfo.UseShellExecute = $false
    $badToolInfo.RedirectStandardOutput = $true
    $badToolInfo.RedirectStandardError = $true
    $badToolInfo.StandardOutputEncoding = [System.Text.UTF8Encoding]::new($false, $true)
    $badToolInfo.StandardErrorEncoding = [System.Text.UTF8Encoding]::new($false, $true)
    $badToolInfo.Environment['PATH'] = "$toolPath$([System.IO.Path]::PathSeparator)$env:PATH"
    $badTool = [System.Diagnostics.Process]::Start($badToolInfo)
    try {
        $badOut = $badTool.StandardOutput.ReadToEndAsync()
        $badErr = $badTool.StandardError.ReadToEndAsync()
        if (-not $badTool.WaitForExit(60000)) { throw 'dotnet cui diagnostic smoke timed out' }
        $diagnostic = $badErr.GetAwaiter().GetResult()
        $null = $badOut.GetAwaiter().GetResult()
        if ($badTool.ExitCode -ne 1 -or -not $diagnostic.Contains('不存在.cs')) {
            throw "installed dotnet cui did not preserve the UTF-8 diagnostic: $diagnostic"
        }
        Write-Host '    installed tool stderr round-tripped UTF-8 diagnostics' -ForegroundColor Green
    }
    finally {
        if (-not $badTool.HasExited) { $badTool.Kill($true); $badTool.WaitForExit() }
        $badTool.Dispose()
    }

    # Run the documented single-file publish. Suppress native symbols only on this command:
    # the template must keep development symbols for dotnet watch.
    if (-not $NoPublish) {
        Step 'publishing the file-based app as one file'
        $miniPublish = Join-Path $miniApp 'publish'
        $miniExe = if ($IsWindows) { "$miniName.exe" } else { $miniName }
        & dotnet publish (Join-Path $miniApp $miniFile) -c $Configuration -p:DebugType=none -o $miniPublish --nologo | Out-Null
        if ($LASTEXITCODE -ne 0) { throw 'the file-based app does not publish' }

        $published = @(Get-ChildItem $miniPublish -File)
        if ($published.Count -ne 1 -or $published[0].Name -cne $miniExe) {
            throw "a publish of $miniFile must leave exactly one file, $miniExe; found: $($published.Name -join ', ')"
        }
        Write-Host ("    one file, {0:N0} B: {1}" -f $published[0].Length, $miniExe) -ForegroundColor Green

        # The other half of the promise: launching that one file opens the window with no console
        # behind it. Whether it does is recorded in the apphost's PE subsystem, so the check reads
        # the published binary rather than trusting the property list that produced it.
        if ($IsWindows) {
            $exeBytes = [System.IO.File]::ReadAllBytes($published[0].FullName)
            $peOffset = [System.BitConverter]::ToInt32($exeBytes, 0x3C)
            $subsystem = [System.BitConverter]::ToUInt16($exeBytes, $peOffset + 24 + 68)
            if ($subsystem -ne 2) {
                throw "the published $miniExe is PE subsystem $subsystem, not 2 (Windows GUI); running it opens a console window"
            }
            $icon = Get-PeIconResourceBytes $published[0].FullName
            if ($icon.Group -eq 0 -or $icon.Images -lt 20000) {
                throw "the published $miniExe embeds no application icon (RT_GROUP_ICON $($icon.Group) B, RT_ICON $($icon.Images) B)"
            }
            Write-Host ("    GUI-subsystem executable with the application icon embedded (RT_ICON {0:N0} B)" -f $icon.Images) -ForegroundColor Green
        }
    }

    if ($IsWindows) {
        Step 'observing the file-based app window'
        if (-not ('CuiMiniWindowProbe' -as [type])) {
            Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class CuiMiniWindowProbe
{
    // IntPtr.Zero is a real NULL class name; PowerShell converts $null to an empty string.
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(IntPtr className, string title);
    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    public static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeoutMs, out IntPtr result);
}
'@
        }
        $psi.Environment['CUISHARP_HEADLESS'] = '0'
        $psi.ArgumentList.Add('--no-build')
        $mini = [System.Diagnostics.Process]::Start($psi)
        try {
            $stdout = $mini.StandardOutput.ReadToEndAsync()
            $stderr = $mini.StandardError.ReadToEndAsync()
            $deadline = [DateTime]::UtcNow.AddSeconds(30)
            $window = [IntPtr]::Zero
            while (-not $mini.HasExited -and [DateTime]::UtcNow -lt $deadline) {
                $window = [CuiMiniWindowProbe]::FindWindow([IntPtr]::Zero, $miniName)
                if ($window -ne [IntPtr]::Zero -and [CuiMiniWindowProbe]::IsWindowVisible($window)) { break }
                Start-Sleep -Milliseconds 50
            }
            if ($window -eq [IntPtr]::Zero -or -not [CuiMiniWindowProbe]::IsWindowVisible($window)) {
                if (-not $mini.HasExited) { $mini.Kill($true); $mini.WaitForExit() }
                throw "dotnet run $miniFile did not open a visible native window: $($stderr.GetAwaiter().GetResult()) $($stdout.GetAwaiter().GetResult())"
            }
            # WM_GETICON (0x007F) answers with the window's own icon and with nothing when only the
            # class icon is in play, so it distinguishes an app that installed ApplicationIcon from
            # one whose window still wears the system default. The icon goes in on the first frame,
            # so poll; a handle from another process cannot be dereferenced here, being non-zero is
            # the whole assertion.
            $hicon = [IntPtr]::Zero
            $deadline = [DateTime]::UtcNow.AddSeconds(10)
            while ([DateTime]::UtcNow -lt $deadline) {
                $sent = [CuiMiniWindowProbe]::SendMessageTimeout($window, 0x007F, [IntPtr]1, [IntPtr]::Zero, 0x0002, 2000, [ref]$hicon)
                if ($sent -ne [IntPtr]::Zero -and $hicon -ne [IntPtr]::Zero) { break }
                $hicon = [IntPtr]::Zero
                Start-Sleep -Milliseconds 100
            }
            if ($hicon -eq [IntPtr]::Zero) {
                if (-not $mini.HasExited) { $mini.Kill($true); $mini.WaitForExit() }
                throw 'the mini app window carries no icon: WM_GETICON(ICON_BIG) answered with nothing'
            }

            # The live half of the documented workflow, on the window that is on screen right now:
            # LiveAttach in the template is what makes `-a` find it, and clicking is what proves the
            # pipe drives this app and not a copy of it. The window title carries a GUID, so the
            # target is unambiguous even when another live CuiSharp window runs on this machine.
            $liveEnv = @{ PATH = "$toolPath$([System.IO.Path]::PathSeparator)$env:PATH" }
            $liveTree = Invoke-Tool 'dotnet' @('cui', 'tree', '-a', $miniName) 120 $liveEnv
            if ($liveTree.Code -ne 0) { throw "dotnet cui tree -a failed on the open window: $($liveTree.Err)" }
            if ($liveTree.Out -notmatch 'Increment') { throw "dotnet cui tree -a printed no Increment button: $($liveTree.Out)" }

            $liveClick = Invoke-Tool 'dotnet' @('cui', 'click', 'Increment', '-a', $miniName) 120 $liveEnv
            if ($liveClick.Code -ne 0 -or $liveClick.Out -notmatch 'Clicked 0 times') {
                throw "the live click did not start a delayed increment: $($liveClick.Err) $($liveClick.Out)"
            }
            $liveDone = Invoke-Tool 'dotnet' @('cui', 'tree', '-a', $miniName, '--wait-text', 'Clicked 1 times', '--details') 120 $liveEnv
            if ($liveDone.Code -ne 0 -or $liveDone.Out -notmatch 'Button "Increment" role=button state=enabled') {
                throw "the live increment did not complete and re-enable the button: $($liveDone.Err) $($liveDone.Out)"
            }
            Write-Host '    the open window accepted a click and showed the delayed result' -ForegroundColor Green

            if (-not [CuiMiniWindowProbe]::PostMessage($window, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)) {
                throw 'could not send WM_CLOSE to the mini app window'
            }
            if (-not $mini.WaitForExit(30000)) { throw 'the mini app did not exit after its window closed' }
            if ($mini.ExitCode -ne 0) { throw "the mini app window failed: $($stderr.GetAwaiter().GetResult())" }
            Write-Host '    visible native window opened and closed cleanly' -ForegroundColor Green
        }
        finally {
            if (-not $mini.HasExited) { $mini.Kill($true); $mini.WaitForExit() }
            $mini.Dispose()
        }
    }
    else { Write-Host '    native window smoke skipped (no portable desktop assumed); headless interaction passed' }

    if ($Browser -and -not $NoPublish) {
        if (-not (Test-Path (Join-Path $root 'artifacts/wasm/cui.a'))) {
            throw 'browser verification needs artifacts/wasm/cui.a; run pwsh tools/build-cui-wasm.ps1 first'
        }

        $miniNetWasm = Join-Path $work 'mini-netwasm'
        $miniWasm = Join-Path $work 'mini-wasm'
        Step 'publishing the file-based app for NetWasm and .NET WebAssembly'
        & dotnet publish $miniPath -c $Configuration -p:CuiTarget=netwasm -o $miniNetWasm --nologo
        if ($LASTEXITCODE -ne 0) { throw 'the file-based app does not publish for netwasm' }
        if (-not (Test-Path (Join-Path $miniNetWasm 'index.html')) -or
            -not (Get-ChildItem (Join-Path $miniNetWasm 'browser') -Filter '*.wasm' -ErrorAction SilentlyContinue)) {
            throw 'the NetWasm publish of the file-based app did not produce index.html and browser/*.wasm'
        }

        & dotnet publish $miniPath -c $Configuration -p:CuiTarget=wasm -o $miniWasm --nologo
        if ($LASTEXITCODE -ne 0) { throw 'the file-based app does not publish for wasm' }
        if (-not (Test-Path (Join-Path $miniWasm 'wwwroot/index.html'))) {
            throw 'the WebAssembly publish of the file-based app did not produce wwwroot/index.html'
        }
        Write-Host '    NetWasm and WebAssembly publish trees are present for the file-based app' -ForegroundColor Green
        Test-BrowserSite $miniNetWasm
        Test-BrowserSite (Join-Path $miniWasm 'wwwroot')
    }

    Write-Host ('templates verified in {0:N1} seconds' -f $elapsed.Elapsed.TotalSeconds) -ForegroundColor Green
}
finally {
    $env:NUGET_PACKAGES = $originalPackages
    $env:MSBUILDDISABLENODEREUSE = $originalNodeReuse
    $env:DOTNET_CLI_USE_MSBUILD_SERVER = $originalBuildServer
    Pop-Location
    if ($Keep) { Write-Host "kept: $work" }
    else {
        # Failed checks retain their scratch only when explicitly requested with -Keep.
        Remove-Item $work -Recurse -Force -ErrorAction Stop
    }
}

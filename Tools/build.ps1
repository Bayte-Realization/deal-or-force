# Build a copy of the game somebody else can run.
#
# Exports, then checks the one thing about this project that an export can silently get
# wrong, then zips. Run it from anywhere:
#
#     powershell -ExecutionPolicy Bypass -File Tools\build.ps1
#
# The check is not ceremony. Almost everything the game reads at runtime - every file under
# `game/`, which is the whole economy, the whole map and every scenario - is read through
# System.IO by filesystem path, not through Godot's `res://`. In the editor that works
# because the working directory is the project. In an exported build `res://` lives inside a
# .pck that System.IO cannot see, so the data has to arrive as real files inside the build.
# It does - the .csproj copies it into the published output, which Godot puts in the
# data_DealOrForce_windows_x86_64 folder beside the executable, and the loader walks up from
# its own assembly to find it. But if that ever stops being true the symptom is a game that
# starts, shows an empty world and says nothing, on somebody else's machine. So the build
# refuses to hand you a folder that would do that.

param(
    [string]$Godot = $env:GODOT_EXECUTABLE,
    [string]$Preset = "Windows Desktop",
    [switch]$Debug,
    [switch]$NoZip,
    [switch]$IncludeExperimentalNativeLuau,
    [switch]$SkipRuntimeVerification,
    # Headless tests cannot compile/draw a GPU material. Opt in on a Windows
    # release workstation; keep GPU-less build servers explicitly separate.
    [switch]$VerifyRenderers,
    [switch]$VerifyDoctrines,
    # The in-game probe permits 420 seconds for a cold campaign load, followed
    # by UI/simulation checks. Its enclosing process must not be killed at 180.
    [ValidateRange(10, 900)][int]$RuntimeVerificationTimeoutSeconds = 600,
    # Explicit recovery after an interrupted import/export. The raw export must
    # already exist; packaging, content checks and executable verification still run.
    [switch]$FinalizeExistingExport,
    [string]$OutputDirectory,
    [switch]$ReplaceExistingOutput,
    # The build makes dof_kernels.dll when the tree has none or a stale one and stops when it
    # cannot. This lets it continue without the library; every native kernel then runs as C#.
    # (Linux: a missing libdof_kernels.so never stops the build, it is only said out loud;
    # this switch lets an unfit or stale one through as "none".)
    [switch]$ShipWithoutNativeKernels,
    # windows: the "Windows Desktop" preset, build\<stamp>\Deal or Force + .zip, as always.
    # linux: the "Linux" preset (x86_64, .NET), build\linux\<stamp>\Deal or Force + .tar.gz.
    # Exported here on Windows; it cannot be started here, so no in-game probe runs for it.
    [ValidateSet('windows', 'linux')][string]$Platform = 'windows',
    # Restore NuGet packages only from this machine's package folder, never from nuget.org.
    # A Linux export needs the linux-x64 .NET runtime packs; without them this names the
    # packages and the export goes on to show what Godot does, ending with "no C#".
    [switch]$OfflineRestore,
    # The "release" line of BUILD_INFO.json. Default: "PortAlpha <version>".
    [string]$ReleaseName,
    # Optional: -WindowsReadyToRun '<absolute path to crossgen2.exe>' with x64 pwsh 7+.
    # Applies only to DealOrForce.dll in a fresh Windows Desktop release export.
    [ValidateNotNullOrEmpty()][string]$WindowsReadyToRun
)

$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot 'PlayerModPackaging.ps1')
. (Join-Path $PSScriptRoot 'PackInspection.ps1')
. (Join-Path $PSScriptRoot 'PlayerNotices.ps1')
. (Join-Path $PSScriptRoot 'NativeKernelsForBuild.ps1')
. (Join-Path $PSScriptRoot 'LinuxBuild.ps1')
. (Join-Path $PSScriptRoot 'LauncherChecks.ps1')
$project = Split-Path -Parent $PSScriptRoot
$linux = $Platform -eq 'linux'
if ($linux -and -not $PSBoundParameters.ContainsKey('Preset')) { $Preset = 'Linux' }
if ($linux -and ($VerifyRenderers -or $VerifyDoctrines)) {
    throw '-VerifyRenderers and -VerifyDoctrines start the exported game, and a Linux build cannot be started on Windows. Run them on a Windows build.'
}
& (Join-Path $PSScriptRoot 'Test-ReleaseVersion.ps1') -ProjectRoot $project
# The folder that ships, named the way it should look on somebody else's desktop. It is also
# the folder that goes into the archive whole - an archive whose entries sit at its root
# empties 572 files into whatever directory it is opened next to, which is a poor first
# impression and an easy way for somebody to end up running the game from their Downloads.
$stamp = Get-Date -Format "yyyy-MM-dd_HH-mm-ss"
$defaultOut = if ($linux) { "build\linux\$stamp\Deal or Force" } else { "build\$stamp\Deal or Force" }
$out = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } else { Join-Path $project $defaultOut }
$allowedBuildRoot = [IO.Path]::GetFullPath((Join-Path $project "build")) + [IO.Path]::DirectorySeparatorChar
if (-not ([IO.Path]::GetFullPath($out)).StartsWith($allowedBuildRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Export output must be a subdirectory of this project build folder.'
}
# Godot's Linux binary is named like the Windows one, with the architecture for an extension;
# it finds "Deal or Force.pck" beside itself by the same rule.
$exeName = if ($linux) { 'Deal or Force.x86_64' } else { 'Deal or Force.exe' }
$exe = Join-Path $out $exeName

$r2rPlan = $null
if ($PSBoundParameters.ContainsKey('WindowsReadyToRun')) {
    if ($linux -or $Preset -ne 'Windows Desktop' -or $Debug -or $FinalizeExistingExport -or
        $ReplaceExistingOutput -or $SkipRuntimeVerification) {
        throw '-WindowsReadyToRun requires a fresh Windows Desktop release and runtime verification. It cannot replace or finalize an existing export.'
    }
    . (Join-Path $PSScriptRoot 'WindowsReadyToRun.ps1')
    $r2rPlan = New-DofR2RPlan -ProjectRoot $project -ExportRoot $out -Compiler $WindowsReadyToRun
}

. (Join-Path $PSScriptRoot 'EngineVersion.ps1')
if ($Godot -and -not (Test-Path -LiteralPath $Godot)) {
    throw "Pass -Godot <matching Godot .NET executable>, or set GODOT_EXECUTABLE. Missing: $Godot"
}
if (-not $Godot) {
    $Godot = Resolve-MatchingGodot -ProjectRoot $project
}
# With redirected output the Windows console wrapper may remain alive after
# its engine child has finished. Invoke the matching engine directly instead.
if ([IO.Path]::GetFileName($Godot).EndsWith('_console.exe', [StringComparison]::OrdinalIgnoreCase)) {
    $nativeEngine = $Godot.Substring(0, $Godot.Length - '_console.exe'.Length) + '.exe'
    if (Test-Path -LiteralPath $nativeEngine -PathType Leaf) { $Godot = $nativeEngine }
}
$engineVersion = (& $Godot --version | Select-Object -Last 1).Trim()
$sdkVersion = ([xml](Get-Content (Join-Path $project 'DealOrForce.csproj') -Raw)).Project.Sdk
$expectedEngine = Get-ExpectedEngineVersionPrefix (Join-Path $project 'DealOrForce.csproj')
if (-not $engineVersion.StartsWith($expectedEngine, [StringComparison]::Ordinal)) {
    throw "Engine $engineVersion does not match SDK $sdkVersion (wants $expectedEngine*). Export with that exact Godot build and its $($expectedEngine)mono templates."
}

function Assert-BuildChild([string]$Target) {
    $resolved = [IO.Path]::GetFullPath($Target)
    if (-not $resolved.StartsWith($allowedBuildRoot, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to modify a path outside the build folder: $resolved"
    }
    return $resolved
}

# Never descend into a private agent checkout, cache or compiled template output.
# Filtering before recursion also prevents these trees leaking into the .pck.
function Copy-PlayerTree([string]$Source, [string]$Destination, [string[]]$ExcludedNames = @()) {
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    foreach ($item in Get-ChildItem -LiteralPath $Source -Force) {
        if ($item.Name -in @('bin', 'obj', 'build', 'tmp', 'tmp_logs', 'bridge.local.json') -or $item.Name -in $ExcludedNames -or
            ($item.Name.StartsWith('.') -and $item.Name -ne '.gdignore') -or
            ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { continue }
        $target = Join-Path $Destination $item.Name
        if ($item.Name -like '*~RF*.TMP') { continue }
        if ($item.PSIsContainer) { Copy-PlayerTree $item.FullName $target $ExcludedNames }
        else { Copy-Item -LiteralPath $item.FullName -Destination $target }
    }
}

# Godot's .NET export wants a solution file named after `dotnet/project/assembly_name`, and
# without one it packs the game, reports a warning rather than an error, and hands you a
# build with no managed assemblies in it - which starts and immediately does nothing.
$solution = Join-Path $project "DealOrForce.sln"
if (-not (Test-Path $solution)) {
    throw "No DealOrForce.sln. Godot needs a solution named after dotnet/project/assembly_name " +
          "in project.godot; without it the export silently produces a build with no C# in it."
}

# There are two dotnet installations on a lot of Windows machines and PATH often finds the
# wrong one first: `C:\Program Files (x86)\dotnet` is a 32-bit host with no SDK at all. Godot
# usually resolves the real one through hostfxr anyway, but making it certain costs a line.
$sdk = "C:\Program Files\dotnet"
if (Test-Path (Join-Path $sdk "dotnet.exe")) { $env:PATH = "$sdk;$env:PATH" }

# Settled before the export, so a tree without a usable Rust toolchain fails in seconds rather
# than after it. See NativeKernelsForBuild.ps1 for why a missing library has to be loud.
$nativeKernel = if ($linux) { Resolve-LinuxNativeKernel -ProjectRoot $project -AllowMissing:$ShipWithoutNativeKernels }
                else { Resolve-WindowsNativeKernel -ProjectRoot $project -AllowMissing:$ShipWithoutNativeKernels }
$kernelFile = if ($linux) { 'libdof_kernels.so' } else { 'dof_kernels.dll' }

if (-not $FinalizeExistingExport) {
Write-Host '== checking source compilation before copying/exporting ==' -ForegroundColor Cyan
& dotnet build (Join-Path $project 'DealOrForce.csproj') --nologo
if ($LASTEXITCODE -ne 0) { throw 'Source compilation failed; no export was started.' }

Write-Host "== exporting ($(if ($Debug) { 'debug' } else { 'release' })) ==" -ForegroundColor Cyan

# The build output lands inside the project, which is convenient and would otherwise be a
# trap: Godot scans every folder under the project and would import three hundred and fifty
# megabytes of finished game as though it were source art, then pack the result into the next
# build. A `.gdignore` makes the editor skip the folder entirely, and it has to exist before
# the editor ever sees the folder, so it is written on the way in rather than on the way out.
$buildRoot = Join-Path $project "build"
New-Item -ItemType Directory -Force -Path $buildRoot | Out-Null
$ignore = Join-Path $buildRoot ".gdignore"
if (-not (Test-Path $ignore)) { New-Item -ItemType File -Path $ignore | Out-Null }

if (Test-Path -LiteralPath $out) {
    if (-not $ReplaceExistingOutput) { throw "Output already exists: $out. Choose a new directory, or explicitly pass -ReplaceExistingOutput." }
    $checkedOutput = Assert-BuildChild $out
    Remove-Item -LiteralPath $checkedOutput -Recurse -Force
}
# Godot will not create the export directory itself: "Prepare Template: The given export
# path doesn't exist."
if ($r2rPlan) { New-Item -ItemType Directory -Path $out -ErrorAction Stop | Out-Null }
else { New-Item -ItemType Directory -Force -Path $out | Out-Null }

$mode = if ($Debug) { "--export-debug" } else { "--export-release" }

# ------------------------------------------------ the editor's tooling stays in the editor
# Godot AI and Fennara register runtime helpers as autoloads in project.godot whenever their
# plugins are enabled, so deleting those lines by hand does not hold - the plugin writes them
# straight back. The scripts they point at live under addons/, which export_presets excludes,
# and the result is a shipped build carrying autoloads whose scripts are not in it: the
# player's log opens with a load failure on every single run. Development hooks also have no
# business running inside somebody else's copy of the game.
#
# Export a dedicated staging copy. Live editors can keep saving project.godot;
# there is no temporary mutation/restoration race and Godot owns serialization.
$stage = Assert-BuildChild (Join-Path $buildRoot (".export-" + [Guid]::NewGuid().ToString('N')))
New-Item -ItemType Directory -Path $stage | Out-Null
foreach ($folder in @('Scripts', 'Scenes', 'game')) {
    Copy-PlayerTree (Join-Path $project $folder) (Join-Path $stage $folder)
}
# game/map_data is read by filesystem path (MapRasterCatalog, TerrainCatalog, WorldMapSource),
# never through res://, and Godot ignores exclude_filter for any PNG that has a .import
# sidecar: it packs the .import and the multimegabyte .ctex into the .pck anyway. Dropping
# the .import sidecars and placing a .gdignore in the staged map_data folder keeps the
# exported .pck completely free of map_data while dotnet publish still ships the real files.
foreach ($mapSubdir in @('game\map_data', 'game\maps')) {
    $stagedMapDir = Join-Path $stage $mapSubdir
    if (Test-Path -LiteralPath $stagedMapDir) {
        Get-ChildItem -LiteralPath $stagedMapDir -Recurse -File -Filter '*.import' | Remove-Item -Force
        New-Item -ItemType File -Path (Join-Path $stagedMapDir '.gdignore') -Force | Out-Null
    }
}
# The export-verification probe is game code that lives under Tools/ (see DealOrForce.csproj).
# It is compiled into the assembly, so the staged copy the export builds from has to carry it,
# or the staged project would not compile and the release gate would fail for the wrong reason.
Copy-PlayerTree (Join-Path $project 'Tools\ExportVerification') (Join-Path $stage 'Tools\ExportVerification')
foreach ($file in @('DealOrForce.csproj', 'DealOrForce.sln', 'GameVersion.props', 'export_presets.cfg', 'icon.ico', 'icon_small.png')) {
    Copy-Item -LiteralPath (Join-Path $project $file) -Destination $stage
}
foreach ($file in @('NuGet.Config', 'nuget.config', 'global.json', 'Directory.Build.props', 'Directory.Build.targets', 'runtimeconfig.template.json')) {
    $source = Join-Path $project $file
    if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $stage -Force }
}
# The locally installed editor Luau DLL can load in a release template but
# corrupt its heap during shutdown. Keep it available to the live editor, not
# implicitly enabled in everybody's build. Workers/managed mods are unaffected.
# The Luau adapter is a Windows DLL: a Linux build never carries its .gdextension, flag or not.
if (-not $IncludeExperimentalNativeLuau -or $linux) {
    $stagedLuau = Join-Path $stage 'game\extensions\luau'
    if (Test-Path -LiteralPath $stagedLuau) {
        Get-ChildItem -LiteralPath $stagedLuau -File -Force |
            Where-Object { $_.Name -in @('luau_script.gdextension', 'luau_script.gdextension.uid') -or $_.Extension -eq '.dll' -or $_.Name.StartsWith('~') } |
            ForEach-Object {
                $checkedAdapterCopy = Assert-BuildChild $_.FullName
                Remove-Item -LiteralPath $checkedAdapterCopy -Force
            }
        Write-Host '  experimental editor Luau binaries omitted from staging; live adapter unchanged' -ForegroundColor DarkGray
    }
}
# Import remaps are identical because resource paths are identical. Reuse the
# imported source assets but never editor/plugin state or native extension lists.
$imported = Join-Path $project '.godot\imported'
if (Test-Path -LiteralPath $imported) {
    New-Item -ItemType Directory -Path (Join-Path $stage '.godot') | Out-Null
    $stagedImports = Join-Path $stage '.godot\imported'
    New-Item -ItemType Directory -Path $stagedImports | Out-Null
    # Copy only cache files referenced by the staged assets. A developer's cache also
    # contains tens of thousands of addon imports that the player project never uses.
    $requiredImports = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    foreach ($settings in Get-ChildItem -LiteralPath $stage -Recurse -File -Filter '*.import') {
        foreach ($match in [regex]::Matches([IO.File]::ReadAllText($settings.FullName), 'res://\.godot/imported/([^"/\\]+)')) {
            $cacheName = $match.Groups[1].Value
            $null = $requiredImports.Add($cacheName)
            $null = $requiredImports.Add([IO.Path]::GetFileNameWithoutExtension($cacheName) + '.md5')
        }
    }
    foreach ($cacheName in $requiredImports) {
        $sourceCache = Join-Path $imported $cacheName
        if (Test-Path -LiteralPath $sourceCache -PathType Leaf) {
            Copy-Item -LiteralPath $sourceCache -Destination $stagedImports
        }
    }
    Write-Host "  reused $($requiredImports.Count) required import-cache entries, not the editor addon cache" -ForegroundColor DarkGray
}

# Prepare from a minimal project as well. Running even this small script in the developer
# project starts every runtime autoload before the script can remove them from the export;
# some of those development servers keep the otherwise-finished headless process alive.
$stagedPrepare = Join-Path $stage 'Tools\prepare_export_project.gd'
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $stagedPrepare) | Out-Null
Copy-Item -LiteralPath (Join-Path $project 'Tools\prepare_export_project.gd') -Destination $stagedPrepare
[IO.File]::WriteAllText((Join-Path $stage 'project.godot'), "config_version=5`n", [Text.UTF8Encoding]::new($false))

# -OfflineRestore: the staged project restores from this machine's package folder and nothing
# else (<clear/> drops nuget.org from every config above it). For a Linux export, ask first
# which packages that leaves out - they are named here, before Godot's publish fails on them.
if ($OfflineRestore) {
    $packageFolder = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
    $offlineConfig = "<?xml version=`"1.0`" encoding=`"utf-8`"?>`n<configuration>`n  <packageSources>`n    <clear />`n" +
        "    <add key=`"this machine`" value=`"$packageFolder`" />`n  </packageSources>`n</configuration>`n"
    [IO.File]::WriteAllText((Join-Path $stage 'NuGet.Config'), $offlineConfig, [Text.UTF8Encoding]::new($false))
    Write-Host "  NuGet restore limited to $packageFolder (-OfflineRestore)" -ForegroundColor DarkGray
    if ($linux) {
        $previousPreference = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            $restoreLines = & dotnet restore (Join-Path $stage 'DealOrForce.csproj') -r linux-x64 -p:SelfContained=true -p:NuGetAudit=false --nologo 2>&1 | ForEach-Object { "$_" }
            $restoreExit = $LASTEXITCODE
        }
        finally { $ErrorActionPreference = $previousPreference }
        $missingPackages = @($restoreLines | ForEach-Object { [regex]::Match($_, 'NU1101[^:]*:[^A-Z]*([A-Z][\w.]+(?:linux-x64|Host\.linux-x64))').Groups[1].Value } |
            Where-Object { $_ } | Sort-Object -Unique)
        if ($restoreExit -ne 0) {
            Write-Warning ("Offline restore for linux-x64 failed (exit $restoreExit). Missing from this machine: " +
                $(if ($missingPackages.Count) { $missingPackages -join ', ' } else { 'see the restore output' }) +
                '. They come from nuget.org on an ordinary (online) build. The export goes on, and its .NET publish will fail.')
            $restoreLines | Select-Object -Last 6 | ForEach-Object { Write-Host "    $_" -ForegroundColor DarkGray }
        }
        else { Write-Host '  linux-x64 runtime packs are on this machine; the export can publish offline' -ForegroundColor Green }
    }
}

# Godot writes a good deal to stderr on a perfectly successful export - deprecation notes,
# the "safe save" grumble, its own plugins' chatter - and with ErrorActionPreference set to
# Stop that ends the script before any of the checks run. Its output is information here,
# not failure, so the preference steps aside for exactly this one call.
$previousPreference = $ErrorActionPreference
$ErrorActionPreference = "Continue"
$exportExitCode = -1
try {
    & $Godot --headless --path $stage --script res://Tools/prepare_export_project.gd -- (Join-Path $project 'project.godot') (Join-Path $stage 'project.godot') 2>&1 | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Unable to serialize the isolated export configuration.' }
    Remove-Item -LiteralPath $stagedPrepare -Force
    & $Godot --headless --editor --path $stage --import 2>&1 | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Isolated project import failed.' }
    & $Godot --headless --path $stage $mode $Preset $exe 2>&1 | Out-Host
    $exportExitCode = $LASTEXITCODE
}
finally {
    $ErrorActionPreference = $previousPreference
    if ($exportExitCode -eq 0) {
        $checkedStage = Assert-BuildChild $stage
        Remove-Item -LiteralPath $checkedStage -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "  isolated export staging removed" -ForegroundColor DarkGray
    } else {
        Write-Host "  isolated export project retained at $stage" -ForegroundColor DarkGray
    }
}
}
else {
    if (-not $OutputDirectory -or -not (Test-Path -LiteralPath $exe -PathType Leaf)) {
        throw 'FinalizeExistingExport requires an explicit build directory containing a raw exported executable.'
    }
    if ($ReplaceExistingOutput) { throw 'Finalization must not replace/delete its input export.' }
    # An ELF binary carries no version resource; the Linux one is checked by its header below.
    if (-not $linux) {
        $actualVersion = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
        $expectedVersion = ([xml](Get-Content -LiteralPath (Join-Path $project 'GameVersion.props') -Raw)).Project.PropertyGroup.Version
        if ($actualVersion -ne $expectedVersion) { throw "Raw export version $actualVersion does not match source $expectedVersion." }
    }
    $stage = Assert-BuildChild (Join-Path (Join-Path $project 'build') ('.finalize-' + [Guid]::NewGuid().ToString('N')))
    New-Item -ItemType Directory -Path $stage | Out-Null
    $exportExitCode = 0
    Write-Host '== finalizing existing raw export; all package/runtime gates remain enabled ==' -ForegroundColor Cyan
}

# Reject a failed engine process AND inspect the actual output. Godot may still
# report an unsuccessful managed publish as an export warning rather than an error.
if ($exportExitCode -ne 0) { throw "Godot export failed with exit code $exportExitCode." }
if (-not (Test-Path $exe)) { throw "Godot produced no executable at $exe." }
if ($linux) { Test-LinuxExecutable $exe }
else { & (Join-Path $PSScriptRoot 'Test-WindowsExecutableIdentity.ps1') -Executable $exe }

# ---------------------------------------------------------------- somewhere to put a mod
# The one folder in the build that belongs to the player rather than to us. Content packs
# travel with the data because they are content, but a mod folder buried a level down among
# `data_DealOrForce_windows_x86_64` is a mod folder nobody finds, so this one sits beside the
# executable. The loader looks in both places.
$modsSource = Join-Path $project "mods"
if (Test-Path $modsSource) {
    New-Item -ItemType Directory -Path (Join-Path $out 'mods') -Force | Out-Null
    foreach ($taskModFolder in Get-BaseBuildModFolders $modsSource) {
        Copy-PlayerTree $taskModFolder.FullName (Join-Path (Join-Path $out 'mods') $taskModFolder.Name)
    }
    # A template that somebody once compiled leaves its bin and obj behind; they are not
    # part of the template and they are not small.
    Get-ChildItem -Path (Join-Path $out "mods") -Recurse -Force -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -eq "bin" -or $_.Name -eq "obj" } |
        ForEach-Object {
            $checkedTemplateOutput = Assert-BuildChild $_.FullName
            Remove-Item -LiteralPath $checkedTemplateOutput -Recurse -Force -ErrorAction SilentlyContinue
        }
}

# ---------------------------------------------------------------------- no unreleased content
# `dlc/` is deliberately not copied. A content pack is paid content, and the first public
# alpha is free: shipping one inactive means handing every player the pack plus the
# entitlements.json that switches it on, which is a paywall anybody can read their way past.
#
# The loader is untouched and still works - DlcLoader returns quietly when the folder is not
# there - so the day there is something to sell, one line here puts it back.
# The launcher is WPF, which exists only on Windows: the Linux build is started directly, and
# its README-LINUX.md says so.
if (-not $linux) { & (Join-Path $PSScriptRoot "build-launcher.ps1") -OutputDirectory $out }

# ---------------------------------------------------------------- one folder of each
# What .NET leaves behind is a folder of assemblies with the game's entire world inside it,
# because the csproj copies `game/**` into the publish output and Godot puts that output in
# `data_<project>_<platform>`. That is the right place for DealOrForce.dll and the wrong one
# for the map: a player opening the build sees `mods` beside the executable, `dlc` twice, and
# no `game` at all until they go looking inside a folder named after a build target.
#
# So `game` comes up to the root. Nothing in the code has to change for it - the loader looks
# for a root that CONTAINS a `game/` folder and walks up from the assembly to find one - and
# it is what makes the duplicate `dlc` go away rather than merely be deleted: with `game` gone
# from `data_...`, that folder no longer qualifies as an install root, so the copy of `dlc`
# inside it is not somewhere the game would look any more.
$dataDirectory = Get-ChildItem -Path $out -Directory -Filter "data_*" -ErrorAction SilentlyContinue |
    Select-Object -First 1
if ($dataDirectory) {
    $dataGame = Join-Path $dataDirectory.FullName "game"
    $rootGame = Join-Path $out "game"
    if (Test-Path $dataGame) {
        if (Test-Path $rootGame) { throw 'Unexpected duplicate game folder in fresh export.' }
        $null = Assert-BuildChild $dataGame
        $null = Assert-BuildChild $rootGame
        Move-Item -LiteralPath $dataGame -Destination $rootGame -Force
        Write-Host "  game moved beside the executable" -ForegroundColor DarkGray
    }
    # Nothing copies dlc beside the executable any more, but the csproj could start publishing
    # it again the moment somebody restores that Content line, so the sweep stays and is now
    # unconditional: whatever put a dlc folder in here, it does not ship.
    $dataDlc = Join-Path $dataDirectory.FullName "dlc"
    if (Test-Path $dataDlc) {
        $null = Assert-BuildChild $dataDlc
        Remove-Item -LiteralPath $dataDlc -Recurse -Force
        Write-Host "  dlc removed from the build" -ForegroundColor DarkGray
    }
    $dataMods = Join-Path $dataDirectory.FullName "mods"
    if ((Test-Path $dataMods) -and (Test-Path (Join-Path $out "mods"))) {
        $null = Assert-BuildChild $dataMods
        Remove-Item -LiteralPath $dataMods -Recurse -Force
        Write-Host "  the second copy of mods removed" -ForegroundColor DarkGray
    }
    if ($nativeKernel) {
        Copy-Item -LiteralPath $nativeKernel.Path -Destination (Join-Path $dataDirectory.FullName $kernelFile) -Force
        Write-Host "  native SIMD kernels bundled: $kernelFile" -ForegroundColor DarkGray
    }
}

Write-Host "== checking the data came with it ==" -ForegroundColor Cyan

# Author permissions and third-party provenance are player-facing redistribution notices.
foreach ($notice in @('LICENSE', 'LICENSE-EXCEPTIONS.md', 'README.md', 'README.ru.md')) {
    Copy-Item -LiteralPath (Join-Path $project $notice) -Destination $out
}
# Keep attribution, including an opt-in native adapter, in one readable file.
Write-PlayerNotices -ProjectRoot $project -OutputDirectory $out
Copy-PlayerChangelogs -ProjectRoot $project -OutputDirectory $out
if ($linux) {
    # How to start it without a launcher, where its files go, what to install for Chinese and
    # Hindi text; and the icon for a desktop entry, which an ELF file cannot carry inside it.
    foreach ($readme in @('README-LINUX.md', 'README-LINUX.ru.md')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "linux\$readme") -Destination $out
    }
    Copy-Item -LiteralPath (Join-Path $project 'icon.png') -Destination (Join-Path $out 'Deal or Force.png')
}

function Get-RequiredMapFiles {
    $coastalFamilies = 'world_standard', 'world_compact', 'world_tactical', 'world_geographic'
    foreach ($asset in 'map.json', 'compiled.json', 'definition.csv', 'ownership.csv', 'provinces.png', 'region_fingerprint.txt') {
        "game\maps\world_geographic\$asset"
        "game\maps\world_compact\1619\$asset"
        "game\maps\world_compact\1986\$asset"
        "game\maps\world_tactical\1619\$asset"
        foreach ($family in $coastalFamilies) { "game\maps\$family\2024\$asset" }
    }
    "game\maps\world_compact\1619\source_states.png"
    "game\maps\world_compact\1986\source_states.png"
    "game\maps\world_compact\2024\source_states.png"
    "game\history\provinces\1619\world_compact_1619\95_districts.csv"
    "game\history\provinces\1619\world_tactical_1619\95_districts.csv"
    "game\common\map_crosswalks\world_standard-world_compact_1619.json"
    "game\common\map_crosswalks\world_standard-world_compact_1986.json"
    "game\common\map_crosswalks\world_standard-world_tactical_1619.json"
    "game\common\map_crosswalks\world_standard-world_geographic.json"
    foreach ($family in $coastalFamilies) { "game\common\map_crosswalks\world_standard-${family}_2024.json" }
}

# Where the game will look: its own folder, then up to seven parents. Anything below the
# build folder counts, because that is what ships.
$needed = @(
    "game\common\goods",
    "game\common\buildings",
    "game\common\production",
    "game\common\defines",
    "game\history\provinces",
    "game\localization\english",
    "game\fonts\NOTICE.txt",
    "game\fonts\OFL.txt",
    "game\map_data\definition.csv",
    "game\map_data\default.map",
    "LICENSE",
    "LICENSE-EXCEPTIONS.md",
    "THIRD_PARTY_NOTICES.md",
    "README.md",
    "README.ru.md",
    "mods"
)

$needed += Get-RequiredMapFiles

# And the other half of a check: things that must NOT be in the build. A missing file is loud
# - the game shows an empty world - but a file that should not have shipped is silent, which
# is why it needs asking about explicitly rather than being left to whoever reads the folder.
$forbidden = @(
    @{ Path = "docs"; Why = "development documentation does not belong in the player package" },
    @{ Path = "licenses"; Why = "redistribution notices belong in THIRD_PARTY_NOTICES.md" },
    @{ Path = "dlc"; Why = "unreleased content pack and its entitlement switch" },
    @{ Path = "LAUNCHER_RU.md"; Why = "internal documentation, and Russian-only at that" },
    @{ Path = ".kilo"; Why = "private nested source checkouts" },
    @{ Path = ".fennara"; Why = "private editor tooling and logs" },
    @{ Path = ".git"; Why = "repository metadata" }
    @{ Path = "bridge.local.json"; Why = "private bridge configuration and connection token" }
)

$assemblies = Get-ChildItem -Path $out -Recurse -Force -Filter "DealOrForce.dll" -ErrorAction SilentlyContinue |
    Select-Object -First 1
if (-not $assemblies) {
    Write-Host ""
    Write-Host "The build has no managed assembly in it - the game is C# and would start into" -ForegroundColor Red
    Write-Host "nothing. Godot reports this as a warning rather than an error, so read the export" -ForegroundColor Red
    Write-Host "output above: the usual cause is a missing or misnamed .sln." -ForegroundColor Red
    if ($linux) {
        Write-Host "For Linux the other cause is the .NET publish for linux-x64: it needs the linux-x64" -ForegroundColor Red
        Write-Host "runtime packs (Microsoft.NETCore.App.Runtime.linux-x64 and its host), which an online" -ForegroundColor Red
        Write-Host "restore fetches from nuget.org and -OfflineRestore cannot." -ForegroundColor Red
    }
    throw "Build has no C#."
}
Write-Host "  managed assembly present: $($assemblies.Directory.Name)" -ForegroundColor Green

if ($r2rPlan) {
    Invoke-DofWindowsR2R -Plan $r2rPlan -Assembly $assemblies.FullName
}

# NativeKernelsLoader looks beside the assembly. Ask the copy that ships, not the one in tmp_logs.
$shippedKernel = Join-Path $assemblies.Directory.FullName $kernelFile
if (Test-Path -LiteralPath $shippedKernel -PathType Leaf) {
    if ($linux) {
        $shippedCheck = Test-LinuxNativeKernel $shippedKernel
        if ($shippedCheck.Problems.Count -gt 0) { throw "The libdof_kernels.so in the build is unfit: $($shippedCheck.Problems -join '; ')." }
        Write-Host "  native kernels beside the assembly: libdof_kernels.so (ELF64 x86-64; loads only on Linux, not checked here)" -ForegroundColor Green
    }
    else {
        $shippedCheck = Test-WindowsNativeKernel $shippedKernel (Get-NativeKernelExpectation $project)
        if ($shippedCheck.Problems.Count -gt 0) { throw "The dof_kernels.dll in the build is unfit: $($shippedCheck.Problems -join '; ')." }
        Write-NativeKernelSummary $shippedCheck 'native kernels beside the assembly'
    }
}
elseif ($nativeKernel) {
    throw "$kernelFile was resolved but is not beside $($assemblies.FullName); the game would run every native kernel as C#."
}
elseif ($linux) {
    Write-Host "  NO libdof_kernels.so in this Linux build: every kernel runs as C# (the game logs [dof-kernels] available=False)" -ForegroundColor Yellow
}
else {
    Write-Host "  NO native kernels in this build (-ShipWithoutNativeKernels): every kernel runs as C#" -ForegroundColor Yellow
}

if ($linux) {
    $linuxProblems = @(Test-LinuxPackage -OutputDirectory $out -DataDirectory $assemblies.Directory.FullName)
    if ($linuxProblems.Count -gt 0) {
        $linuxProblems | ForEach-Object { Write-Host "    $_" -ForegroundColor Red }
        throw 'The Linux package is not a Linux game: see the lines above.'
    }
    Write-Host '  the .NET runtime is linux-x64 and no native Windows image is in the package' -ForegroundColor Green
}

$missing = @()
foreach ($item in $needed) {
    if (-not (Test-Path -LiteralPath (Join-Path $out $item))) { $missing += $item }
}

if ($missing.Count -gt 0) {
    Write-Host ""
    Write-Host "The build is missing data the game reads by filesystem path:" -ForegroundColor Red
    $missing | ForEach-Object { Write-Host "    $_" -ForegroundColor Red }
    Write-Host ""
    Write-Host "This build would start and show an empty world. The data is copied by the" -ForegroundColor Yellow
    Write-Host "<Content Include=`"game\**`" /> items in DealOrForce.csproj and then moved up" -ForegroundColor Yellow
    Write-Host "beside the executable by this script; check the Content items first." -ForegroundColor Yellow
    throw "Build incomplete."
}

$leaked = @()
foreach ($item in $forbidden) {
    $found = Get-ChildItem -Path $out -Recurse -Force -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -like "*\$($item.Path)" } | Select-Object -First 1
    if ($found) { $leaked += $item }
}

if ($leaked.Count -gt 0) {
    Write-Host ""
    Write-Host "The build contains things a player should not be given:" -ForegroundColor Red
    $leaked | ForEach-Object { Write-Host "    $($_.Path)  -  $($_.Why)" -ForegroundColor Red }
    Write-Host ""
    Write-Host "Nothing here is fatal to the game, which is the problem: it ships quietly." -ForegroundColor Yellow
    throw "Build carries material that must not ship."
}

$size = [math]::Round((Get-ChildItem -Path $out -Recurse -Force | Measure-Object -Property Length -Sum).Sum / 1MB, 1)
Write-Host "  every data folder the game needs is in the build ($size MB)" -ForegroundColor Green
Write-Host "  nothing in the build that should not be there" -ForegroundColor Green

# ------------------------------------------------------------- one copy of the map, not two
# Everything under game/map_data is read by filesystem path and nothing in the game loads it
# through res://, so the export preset excludes it from the archive and the csproj Content
# items put it in as real files. Both halves have to hold, and the failure is silent in both
# directions: a raster inside the .pck is tens of megabytes nobody ever reads, and a raster
# missing from the folder is a game that starts and shows an empty world. So the archive is
# asked directly, and the folder is asked as well.
$pck = Join-Path $out 'Deal or Force.pck'
if (Test-Path -LiteralPath $pck) {
    # Re-exporting a retained stage must not turn earlier probe output into
    # player content. Inspect the actual archive, not just loose directories.
    $packedEvidence = @(Get-PackEntry -Path $pck | Where-Object {
        $_.Path -match '^verification(?:[-/]|$)'
    })
    if ($packedEvidence.Count -gt 0) {
        throw "Verification evidence must not be packed in the player archive: $($packedEvidence[0].Path)"
    }
    if ((Get-PackSize -Path $pck -Filter 'docs/*').Count -gt 0) {
        throw "Development documentation must not be packed in the player archive."
    }
    foreach ($mapPackFilter in @('game/map_data/*', 'game/maps/*')) {
        $packedMap = Get-PackSize -Path $pck -Filter $mapPackFilter
        if ($packedMap.Count -gt 0) {
            Write-Host ""
            Write-Host "The archive still packs $($packedMap.Count) $mapPackFilter entr(y/ies) ($([math]::Round($packedMap.Bytes/1MB,2)) MB)," -ForegroundColor Red
            Write-Host "and the same rasters are also sitting beside it as real files - the game reads them by path and" -ForegroundColor Red
            Write-Host "never opens the copies in the archive." -ForegroundColor Red
            throw "Map rasters are packaged twice ($mapPackFilter)."
        }
    }
}
if (-not (Test-Path -LiteralPath (Join-Path $out 'game\map_data\provinces.png'))) {
    Write-Host ""
    Write-Host "The real files the map loader needs are not beside the executable. They arrive" -ForegroundColor Red
    Write-Host "through the Content items in DealOrForce.csproj - check them before shipping." -ForegroundColor Red
    throw "Map rasters are missing from the build."
}
Write-Host "  the map rasters ship once, as real files the loader can open" -ForegroundColor Green
if ($linux) {
    Write-Host '== the in-game probe is not run: a Linux binary does not start on Windows ==' -ForegroundColor Yellow
    Write-Host '   On Linux: DOF_VERIFICATION_DOCUMENTS=/tmp/dof-verify ./"Deal or Force.x86_64" --headless -- --verify-build' -ForegroundColor Yellow
    Write-Host '   must end EXPORT_VERIFY failures=0 (docs/LINUX.md).' -ForegroundColor Yellow
}
elseif (-not $SkipRuntimeVerification) {
    Write-Host '== verifying the actual exported executable ==' -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'verify-build.ps1') -Executable $exe -LogDirectory (Join-Path $stage 'verification') -TimeoutSeconds $RuntimeVerificationTimeoutSeconds
}
if ($VerifyRenderers) {
    Write-Host '== verifying real GPU map surfaces (OpenGL + ANGLE + Forward+) ==' -ForegroundColor Cyan
    # Evidence/profile folders are development output, not part of the player package.
    $rendererVerifier = Join-Path $PSScriptRoot 'verify-renderers.ps1'
    $rendererEvidence = Join-Path $stage 'verification-renderers'
    if ($PSVersionTable.PSVersion -lt [version]'7.4') {
        # The renderer probe uses Start-Process -Environment, absent in Windows
        # PowerShell 5.1. Keep the documented build entrypoint working there too.
        $rendererShell = Get-Command pwsh -ErrorAction SilentlyContinue
        if (-not $rendererShell) { throw 'GPU verification requires PowerShell 7.4+. Run this build with pwsh, or omit -VerifyRenderers on a GPU-less machine.' }
        & $rendererShell.Source -NoProfile -File $rendererVerifier -Executable $exe -TimeoutSeconds $RuntimeVerificationTimeoutSeconds -OutputDirectory $rendererEvidence
        if ($LASTEXITCODE -ne 0) { throw "GPU verification failed (exit $LASTEXITCODE); evidence: $rendererEvidence" }
    }
    else { & $rendererVerifier -Executable $exe -TimeoutSeconds $RuntimeVerificationTimeoutSeconds -OutputDirectory $rendererEvidence }
}

if ($VerifyDoctrines) {
    Write-Host '== verifying complete doctrines and real UI in the exported executable ==' -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'verify-doctrines.ps1') -Executable $exe `
        -LogDirectory (Join-Path $stage 'verification-doctrines') -TimeoutSeconds $RuntimeVerificationTimeoutSeconds
}

# ---------------------------------------------------------------- what this build is
# Written after every check and before the archive, so the archive carries it. The launcher
# verifies these hashes (Tools/Launcher/LauncherTools.cs, BuildManifest).
$version = ([xml](Get-Content -LiteralPath (Join-Path $project 'GameVersion.props') -Raw)).Project.PropertyGroup.Version
$versionSource = [IO.File]::ReadAllText((Join-Path $project 'Scripts/Simulation/GameBuildInfo.cs'))
$versionSuffix = [regex]::Match($versionSource, 'public const string VersionSuffix = "([^"]*)"').Groups[1].Value
$dataName = $assemblies.Directory.Name
$manifestFiles = @($exeName, 'Deal or Force.pck', "$dataName/DealOrForce.dll", "$dataName/DealOrForce.Rules.dll")
$manifestFiles += @('CHANGELOG.md', 'CHANGELOG.ru.md')
$manifestFiles += @(Get-ChildItem -LiteralPath (Join-Path $out 'changelogs') -File | ForEach-Object { "changelogs/$($_.Name)" })
if (-not $linux) { $manifestFiles += 'Deal or Force Launcher.exe' }
if (Test-Path -LiteralPath $shippedKernel -PathType Leaf) { $manifestFiles += "$dataName/$kernelFile" }
Write-BuildInfo -OutputDirectory $out -ProjectRoot $project `
    -Release $(if ($ReleaseName) { $ReleaseName } else { "PortAlpha $version$versionSuffix" }) `
    -Engine (Format-EngineName $engineVersion (Join-Path $project 'DealOrForce.csproj')) `
    -Platform $(if ($linux) { 'linux-x86_64' } else { 'windows-x86_64' }) -Files $manifestFiles `
    -NativeKernels $(if (Test-Path -LiteralPath $shippedKernel -PathType Leaf) { $kernelFile } else { 'none: every kernel runs as C#' })

if (-not $linux) { Assert-LauncherFolder $out }

# ---------------------------------------------------------------- something to send
if (-not $NoZip) {
    if ($linux) {
        # A .tar.gz, because a zip made on Windows carries no executable bit and the player
        # would have to chmod the binary before it starts.
        $archive = Join-Path $project "build\linux\Deal or Force $stamp linux-x86_64.tar.gz"
        if (Test-Path -LiteralPath $archive) { throw "Archive already exists: $archive" }
        Write-Host "== packing .tar.gz ==" -ForegroundColor Cyan
        Write-TarGz -SourceFolder $out -Archive $archive -Executables @($exeName)
        Write-Host ("  {0} ({1:N0} MB)" -f $archive, ((Get-Item -LiteralPath $archive).Length / 1MB)) -ForegroundColor Green
    }
    else {
        $zip = Join-Path $project "build\Deal or Force $stamp.zip"
        if (Test-Path -LiteralPath $zip) { throw "Archive already exists: $zip" }
        Write-Host "== zipping ==" -ForegroundColor Cyan
        & (Join-Path $PSScriptRoot 'package-build.ps1') -OutputDirectory $out -Archive $zip
    }
}

Write-Host ""
if ($NoZip) {
    Write-Host "Done. Verified game folder: $out" -ForegroundColor Cyan
} else {
    Write-Host "Done. The archive unpacks to a single folder called 'Deal or Force'." -ForegroundColor Cyan
}
if ($linux) {
    Write-Host "Run ./`"$exeName`" inside that folder on Linux (docs/LINUX.md); keep the data folders beside it." -ForegroundColor Cyan
    if (-not (Test-Path -LiteralPath $shippedKernel -PathType Leaf)) {
        Write-Warning 'This Linux build has no libdof_kernels.so: every native kernel runs as C#. Build it inside Linux with Tools/build-native-kernels.sh.'
    }
}
else {
    Write-Host 'Run the .exe inside that folder; keep the data folders beside it.' -ForegroundColor Cyan
    if (-not (Test-Path -LiteralPath $shippedKernel -PathType Leaf)) {
        Write-Warning 'This build has no dof_kernels.dll (-ShipWithoutNativeKernels): every native kernel runs as C#.'
    }
}

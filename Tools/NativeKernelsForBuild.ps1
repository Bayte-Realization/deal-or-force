# The native kernels a Windows build ships with, or a loud reason why not.
#
# dof_kernels.dll is optional at run time: NativeKernelsLoader falls back to C# when it cannot
# load the library and says so only in the game's own log. That is the right behaviour on a
# player's machine and the wrong one in a build script, because it hides two quiet failures:
#   - the tree being built has no Windows build of native/dof_kernels (a tree where only the
#     Android libraries were ever built; the dof-rc1 builds of 2 Dec 2026 shipped like that),
#     or one older than its Rust sources, which lacks the newer kernels' capability bits;
#   - the library depends on VCRUNTIME140.dll, which neither Godot nor .NET ship or need, so it
#     loads on a developer's machine and not on a player's without the VC++ redistributable.
# Both end the same way: every kernel (diplomacy, market, distances, map raster bakes, the
# wartime graph, economy and combat) runs as C#. So the build builds the library when it is
# missing or stale, loads what it is about to ship and asks it for its ABI and capabilities,
# and refuses to continue when it cannot - unless it was told to ship without the library.

function Get-PeImportNames([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $reader = New-Object IO.BinaryReader($stream)
    try {
        $stream.Position = 0x3C; $peOffset = $reader.ReadInt32()
        $stream.Position = $peOffset
        if ($reader.ReadUInt32() -ne 0x4550) { throw "$Path is not a PE image." }
        $machine = $reader.ReadUInt16(); $sectionCount = $reader.ReadUInt16()
        $stream.Position = $peOffset + 20; $optionalSize = $reader.ReadUInt16()
        $optional = $peOffset + 24
        $stream.Position = $optional
        $directories = if ($reader.ReadUInt16() -eq 0x20B) { $optional + 112 } else { $optional + 96 }
        $stream.Position = $directories + 8; $importRva = $reader.ReadUInt32()
        $sections = @()
        for ($i = 0; $i -lt $sectionCount; $i++) {
            $stream.Position = $optional + $optionalSize + 40 * $i + 8
            $virtualSize = $reader.ReadUInt32(); $virtualAddress = $reader.ReadUInt32()
            $rawSize = $reader.ReadUInt32(); $rawPointer = $reader.ReadUInt32()
            $sections += , @($virtualAddress, [Math]::Max($virtualSize, $rawSize), $rawPointer)
        }
        $toOffset = {
            param([uint32]$rva)
            foreach ($section in $sections) {
                if ($rva -ge $section[0] -and $rva -lt $section[0] + $section[1]) { return $rva - $section[0] + $section[2] }
            }
            throw "RVA $rva lies outside every section of $Path."
        }
        $imports = @()
        if ($importRva -ne 0) {
            $descriptor = & $toOffset $importRva
            while ($true) {
                $stream.Position = $descriptor + 12; $nameRva = $reader.ReadUInt32()
                if ($nameRva -eq 0) { break }
                $stream.Position = & $toOffset $nameRva
                $name = New-Object Text.StringBuilder
                while (($byte = $reader.ReadByte()) -ne 0) { [void]$name.Append([char]$byte) }
                $imports += $name.ToString()
                $descriptor += 20
            }
        }
        [pscustomobject]@{ Machine = $machine; Imports = $imports }
    }
    finally { $reader.Dispose() }
}

# What the game's loader accepts, read from the loader itself so the two cannot drift apart:
# its ABI version and every capability bit except the ones that only report the CPU.
function Get-NativeKernelExpectation([string]$ProjectRoot) {
    $loader = Join-Path $ProjectRoot 'Scripts\Simulation\Kernels\NativeKernelsLoader.cs'
    $text = [IO.File]::ReadAllText($loader)
    $abi = [regex]::Match($text, 'ExpectedAbiVersion\s*=\s*(\d+)')
    $caps = [regex]::Matches($text, 'public const uint (Cap\w+)\s*=\s*1u\s*<<\s*(\d+);')
    if (-not $abi.Success -or $caps.Count -eq 0) {
        throw "Cannot read the expected ABI and capability bits from $loader; update Tools\NativeKernelsForBuild.ps1 with it."
    }
    $required = [uint32]0
    foreach ($cap in $caps) {
        if ($cap.Groups[1].Value -match 'Avx|Neon|Sse') { continue }
        $required = $required -bor ([uint32]1 -shl [int]$cap.Groups[2].Value)
    }
    [pscustomobject]@{ Abi = [uint32]$abi.Groups[1].Value; RequiredCaps = $required }
}

# Loads the library in a separate process (so nothing here keeps the file open) and returns
# what it reports, plus every reason it must not ship. An empty Problems list means it is fit.
function Test-WindowsNativeKernel([string]$Path, $Expectation) {
    $problems = @()
    $pe = Get-PeImportNames $Path
    if ($pe.Machine -ne 0x8664) { $problems += ('it is not an x64 library (machine 0x{0:X4})' -f $pe.Machine) }
    $runtimeImports = @($pe.Imports | Where-Object { $_ -match '^(vcruntime|msvcp|api-ms-win-crt-)' })
    if ($runtimeImports.Count -gt 0) {
        $problems += "it needs the Visual C++ runtime ($($runtimeImports -join ', ')), which players do not necessarily have; build it with -C target-feature=+crt-static"
    }
    $probe = {
        param([string]$Library)
        try {
            $quoted = $Library.Replace('"', '""')
            $source = 'using System.Runtime.InteropServices; public static class DofKernelProbe {' +
                ' [DllImport(@"' + $quoted + '")] public static extern uint dof_kernels_abi_version();' +
                ' [DllImport(@"' + $quoted + '")] public static extern uint dof_kernels_capabilities();' +
                ' [DllImport(@"' + $quoted + '")] public static extern uint dof_kernels_simd_level(); }'
            Add-Type -TypeDefinition $source
            [pscustomobject]@{ Abi = [DofKernelProbe]::dof_kernels_abi_version(); Caps = [DofKernelProbe]::dof_kernels_capabilities(); Simd = [DofKernelProbe]::dof_kernels_simd_level(); Error = '' }
        }
        catch { [pscustomobject]@{ Abi = 0; Caps = 0; Simd = 0; Error = $_.Exception.Message } }
    }
    $shell = (Get-Process -Id $PID).Path
    $report = & $shell -NoProfile -NonInteractive -Command $probe -args $Path | Select-Object -Last 1
    if (-not $report) { $problems += 'a separate process could not load it at all' }
    elseif ($report.Error) { $problems += "it does not load: $($report.Error)" }
    else {
        if ([uint32]$report.Abi -ne $Expectation.Abi) { $problems += "it reports ABI $($report.Abi), the game expects $($Expectation.Abi)" }
        $missingCaps = $Expectation.RequiredCaps -band (-bnot [uint32]$report.Caps)
        if ($missingCaps -ne 0) { $problems += ('it lacks capability bits 0x{0:X} that the game uses' -f $missingCaps) }
    }
    [pscustomobject]@{
        Path = $Path; Problems = $problems; Imports = $pe.Imports
        Abi = if ($report) { [uint32]$report.Abi } else { 0 }
        Caps = if ($report) { [uint32]$report.Caps } else { 0 }
        Simd = if ($report) { [uint32]$report.Simd } else { 0 }
        Built = (Get-Item -LiteralPath $Path).LastWriteTime
    }
}

# The newest input of the Windows library: its Rust sources and the script that sets its flags.
function Get-NativeKernelSourceStamp([string]$ProjectRoot) {
    $crate = Join-Path $ProjectRoot 'native\dof_kernels'
    $inputs = @(Get-ChildItem -LiteralPath (Join-Path $crate 'src') -Recurse -File)
    foreach ($name in @('Cargo.toml', 'Cargo.lock', 'build.rs')) {
        $file = Join-Path $crate $name
        if (Test-Path -LiteralPath $file -PathType Leaf) { $inputs += Get-Item -LiteralPath $file }
    }
    $inputs += Get-Item -LiteralPath (Join-Path $ProjectRoot 'Tools\build-native-kernels.ps1')
    $inputs | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
}

function Write-NativeKernelSummary($Kernel, [string]$Prefix) {
    $simd = switch ($Kernel.Simd) { 2 { 'AVX2' } 1 { 'SSE2' } default { "SIMD level $($Kernel.Simd)" } }
    Write-Host ("  {0}: abi {1}, caps 0x{2:X}, {3} on this CPU, built {4:yyyy-MM-dd HH:mm}, imports {5}" -f
        $Prefix, $Kernel.Abi, $Kernel.Caps, $simd, $Kernel.Built, ($Kernel.Imports -join ' ')) -ForegroundColor Green
}

# Returns the checked library to bundle; builds it first when the tree has none or a stale one.
# Without -AllowMissing every failure is fatal. With it the build continues without the library,
# and says so.
function Resolve-WindowsNativeKernel([string]$ProjectRoot, [switch]$AllowMissing) {
    Write-Host '== native SIMD kernels (dof_kernels.dll) ==' -ForegroundColor Cyan
    $expectation = Get-NativeKernelExpectation $ProjectRoot
    $staged = Join-Path $ProjectRoot 'tmp_logs\native_kernels\win-x64\dof_kernels.dll'
    $newestSource = Get-NativeKernelSourceStamp $ProjectRoot
    $reason = $null
    if (-not (Test-Path -LiteralPath $staged -PathType Leaf)) {
        $reason = 'this tree has no Windows build of native\dof_kernels'
    }
    elseif ((Get-Item -LiteralPath $staged).LastWriteTimeUtc -lt $newestSource.LastWriteTimeUtc) {
        $reason = "$($newestSource.Name) ($($newestSource.LastWriteTime.ToString('yyyy-MM-dd HH:mm'))) is newer than the built library ($((Get-Item -LiteralPath $staged).LastWriteTime.ToString('yyyy-MM-dd HH:mm')))"
    }
    else {
        $kernel = Test-WindowsNativeKernel $staged $expectation
        if ($kernel.Problems.Count -eq 0) {
            Write-NativeKernelSummary $kernel 'up to date'
            return $kernel
        }
        $reason = 'the built library is unfit: ' + ($kernel.Problems -join '; ')
    }

    Write-Host "  building it: $reason" -ForegroundColor Yellow
    $shell = (Get-Process -Id $PID).Path
    $builder = Join-Path $ProjectRoot 'Tools\build-native-kernels.ps1'
    # A child process: the builder changes PATH and CARGO_TARGET_DIR, and cargo reports
    # progress on stderr, which this script's ErrorActionPreference would turn into a stop.
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        # Each line as plain text: Windows PowerShell would print cargo's stderr as error records.
        & $shell -NoProfile -ExecutionPolicy Bypass -File $builder -Targets win64 -NoDeploy 2>&1 | ForEach-Object { Write-Host "    $_" }
        $builderExit = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previousPreference }

    $failure = $null
    if ($builderExit -ne 0) {
        $failure = "Tools\build-native-kernels.ps1 -Targets win64 failed (exit $builderExit); its output is above"
    }
    elseif (-not (Test-Path -LiteralPath $staged -PathType Leaf)) {
        $failure = "Tools\build-native-kernels.ps1 reported success and left no $staged"
    }
    else {
        # Cargo leaves an up-to-date library untouched and Copy-Item keeps its old time, so the
        # stage is stamped now: it has just been confirmed against the current sources.
        (Get-Item -LiteralPath $staged).LastWriteTimeUtc = [DateTime]::UtcNow
        $kernel = Test-WindowsNativeKernel $staged $expectation
        if ($kernel.Problems.Count -eq 0) {
            Write-NativeKernelSummary $kernel 'built'
            return $kernel
        }
        $failure = 'the freshly built library is unfit: ' + ($kernel.Problems -join '; ')
    }

    $explanation = "This build would ship without dof_kernels.dll: $reason, and $failure. " +
        'Without the library every native kernel (diplomacy, market, distances, map raster bakes, the wartime graph, ' +
        'economy and combat) runs as C#, and the game admits it only in its own log. Install Rust from https://rustup.rs ' +
        'with the Visual Studio C++ build tools and build again; the build makes the library itself.'
    if (-not $AllowMissing) {
        throw ($explanation + ' To ship without it on purpose, pass -ShipWithoutNativeKernels.')
    }
    Write-Warning ($explanation + ' Continuing because -ShipWithoutNativeKernels was passed.')
    return $null
}

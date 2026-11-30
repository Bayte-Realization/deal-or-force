#requires -Version 7.4
# Reads a Windows crash dump of the game without a debugger: the exception, the registers
# and the native stack of the faulting thread, as module+offset. Frames are unwound with the
# .pdata of the module files on disk, so no symbols are needed; managed (JIT) frames have no
# such data and end the walk.
#
# Windows keeps the last crash dumps in %LOCALAPPDATA%\CrashDumps when local dumps are on:
#
#   pwsh -File Tools\CrashDumps\Read-MiniDumpStack.ps1 -Dump "$env:LOCALAPPDATA\CrashDumps\Deal or Force.exe.53504.dmp"
#
# -Scan adds every stack slot that points into a module, for a stack the walk cannot follow.
# -Modules lists what was loaded from outside Windows and the game folder: injected hooks
# and overlays show up there.
param(
    [Parameter(Mandatory)][string]$Dump,
    [ValidateRange(1, 200)][int]$Frames = 40,
    [switch]$Scan,
    [switch]$Modules
)
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $PSScriptRoot 'MiniDumpStack.cs')
$reader = [MiniDumpStack]::new((Resolve-Path -LiteralPath $Dump).Path)
if ($null -eq $reader.ExceptionRegs) { throw 'This dump has no exception record; it is a snapshot, not a crash.' }
$reader.DumpRegs($reader.ExceptionRegs, $reader.ExceptionRip)
$reader.Walk($reader.ExceptionThread, $Frames)
if ($Scan) { $reader.Scan($reader.ExceptionThread, 60) }
$reader.Out.ToString().TrimEnd()
if ($Modules) {
    $game = $reader.Modules | Where-Object { -not $_.Unloaded -and $_.Path -match '\.exe$' } | Select-Object -First 1
    $roots = @($env:WINDIR, $(if ($game) { Split-Path -Parent $game.Path })) | Where-Object { $_ } | ForEach-Object { $_.TrimEnd('\') + '\' }
    '--- loaded from outside Windows and the game folder'
    $reader.Modules | Where-Object { $path = $_.Path; -not $_.Unloaded -and -not ($roots | Where-Object { $path.StartsWith($_, [StringComparison]::OrdinalIgnoreCase) }) } |
        ForEach-Object { '  ' + $_.Path }
}

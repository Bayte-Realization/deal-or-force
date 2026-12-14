#requires -Version 7.4
# The engine-only case for the exit crash under OBS game capture: a stock Godot export
# template, an empty project named like the game, no C# and no game code.
#
# With an OBS game-capture source that matches the window "Deal or Force", the native
# OpenGL run quits normally and still ends with exit code -1073741819. The same run exits
# with 0 on ANGLE, Vulkan and Direct3D 12, when it quits before OBS has hooked it, and under
# an executable name OBS refuses to hook (devenv.exe is on its list).
# Background: docs/OPENGL_EXIT_CRASH_OBS_HOOK_2026_11_30_RU.md
#
#   pwsh -File Tools\CaptureHookExitCase\Run-CaptureHookExitCase.ps1 -OutputDirectory tmp_logs\hook-case
#   ... -ExeName devenv.exe                      the control: OBS does not hook it
#   ... -Driver opengl3_angle | vulkan | d3d12   hooked, exits with 0
#   ... -Seconds 1                               quits before OBS hooks
param(
    [string]$Engine = 'C:\GodotEngineNet 4.8-stable\Godot_v4.8-stable_mono_win64.exe',
    [string]$Template = (Join-Path $env:APPDATA 'Godot\export_templates\4.8.stable.mono\windows_release_x86_64.exe'),
    [string]$ExeName = 'Deal or Force.exe',
    [ValidateSet('opengl3', 'opengl3_angle', 'vulkan', 'd3d12')][string]$Driver = 'opengl3',
    [ValidateRange(1, 20)][int]$Runs = 3,
    [ValidateRange(1, 60)][int]$Seconds = 12,
    [Parameter(Mandatory)][string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use a new output directory; earlier evidence is never overwritten.' }
New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
New-Item -ItemType File -Path (Join-Path $OutputDirectory '.gdignore') | Out-Null
$out = (Resolve-Path -LiteralPath $OutputDirectory).Path
$project = Join-Path $PSScriptRoot 'project'
$exe = Join-Path $out $ExeName
Copy-Item -LiteralPath $Template -Destination $exe
$pack = [IO.Path]::ChangeExtension($exe, '.pck')

# A release template takes its project only from the .pck beside it. The engine packs it
# with its own profile folder, so the editor settings of this machine are not touched.
$packProfile = Join-Path $out 'pack-profile'
New-Item -ItemType Directory -Path $packProfile | Out-Null
$packer = Start-Process -FilePath $Engine -WindowStyle Hidden -PassThru `
    -ArgumentList @('--headless', '--path', ('"' + $project + '"'), '-s', 'res://pack.gd') `
    -Environment @{ APPDATA = $packProfile; DOF_MINIMAL_PCK = $pack } `
    -RedirectStandardOutput (Join-Path $out 'pack.stdout.log') -RedirectStandardError (Join-Path $out 'pack.stderr.log')
$null = $packer.Handle
if (-not $packer.WaitForExit(120000)) { Stop-Process -Id $packer.Id -ErrorAction SilentlyContinue; throw 'Packing the project timed out.' }
if ($packer.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $pack)) { throw "Packing the project failed (exit $($packer.ExitCode)); see $out" }

$method = if ($Driver -like 'opengl3*') { 'gl_compatibility' } else { 'forward_plus' }
for ($run = 1; $run -le $Runs; $run++) {
    $folder = Join-Path $out "run-$run"
    $roaming = Join-Path $folder 'roaming'
    New-Item -ItemType Directory -Path $roaming | Out-Null
    # Not hidden: OBS hooks only a visible window. The project keeps the window small,
    # unfocused and outside every monitor.
    $process = Start-Process -FilePath $exe -WorkingDirectory $out -PassThru `
        -ArgumentList @('--rendering-method', $method, '--rendering-driver', $Driver) `
        -Environment @{ APPDATA = $roaming; DOF_MINIMAL_SECONDS = "$Seconds" } `
        -RedirectStandardOutput (Join-Path $folder 'stdout.log') -RedirectStandardError (Join-Path $folder 'stderr.log')
    $null = $process.Handle
    $hooks = [Collections.Generic.SortedSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds + 120)
    $timedOut = $false
    while (-not $process.WaitForExit(500)) {
        if ([DateTime]::UtcNow -ge $deadline) { Stop-Process -Id $process.Id -ErrorAction SilentlyContinue; $timedOut = $true; break }
        try {
            $process.Refresh()
            foreach ($module in $process.Modules) { if ($module.ModuleName -match 'hook') { $null = $hooks.Add($module.ModuleName) } }
        } catch { } # The module list cannot be read while the process starts or exits.
    }
    $process.WaitForExit()
    $stdout = [IO.File]::ReadAllText((Join-Path $folder 'stdout.log'))
    $hooked = if ($hooks.Count -gt 0) { $hooks -join ', ' } else { 'none' }
    $result = if ($timedOut) { 'TIMEOUT' } else { "exit=$($process.ExitCode)" }
    Write-Host ("run {0}: {1} driver={2} exe='{3}' hook={4} quit-normally={5}" -f $run, $result, $Driver, $ExeName, $hooked, ($stdout -match 'MINIMAL quitting normally'))
}

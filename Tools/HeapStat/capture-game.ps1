# Records one walk of the game's managed heap: starts the game headless from this worktree through the verification
# probe (so the owner's editor and saves are not touched), waits until the campaign has loaded, and runs dotnet-trace.
# The worktree needs an import cache (.godot/imported) and a built game assembly. Read the result with:
#   dotnet run --project Tools/HeapStat -c Release -- tmp_logs\heap-game.nettrace 40 1000000
param(
    [string]$Godot = 'C:\GodotEngineNet 4.8-RC1\Godot_v4.8-rc1_mono_win64_console.exe',
    [string]$MapPack = 'world_compact',
    [string]$Step = '',
    # The line of the probe's log the heap is walked after; a late save (-Step '--verify-late-save <copy under TEMP>')
    # is loaded later than the new campaign: -Until 'copied late campaign loads paused'.
    [string]$Until = 'managed campaign finish loading',
    [int]$Minutes = 9,
    [int]$Seconds = 15,
    [string]$Out = 'heap-game'
)
$project = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$documents = Join-Path $env:TEMP 'dof-heapstat-documents'
New-Item -ItemType Directory -Force (Join-Path $documents 'settings'), (Join-Path $project 'tmp_logs') | Out-Null
"{`"map_pack`":`"$MapPack`"}" | Set-Content -Encoding ascii (Join-Path $documents 'settings\settings.json')
$log = Join-Path $project "tmp_logs\$Out.log"
$trace = Join-Path $project "tmp_logs\$Out.nettrace"
Remove-Item $log, $trace -ErrorAction SilentlyContinue
$bat = Join-Path $project "tmp_logs\$Out.bat"
@"
@echo off
cd /d "$project"
set DOF_VERIFICATION_DOCUMENTS=$documents
"$Godot" --headless --path "$project" -- --verify-build --verify-development --verify-build-output "$documents\captures" $Step > "$log" 2>&1
echo GAME_EXIT=%errorlevel% >> "$log"
"@ | Set-Content -Encoding ascii $bat
# Hidden and detached: a run started from the agent's shell dies with it and leaves a terminal window.
$started = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
    CommandLine = "cmd.exe /c `"$bat`""
    ProcessStartupInformation = (New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ ShowWindow = [uint16]0 })
}
"started cmd pid=$($started.ProcessId)"
$deadline = (Get-Date).AddMinutes($Minutes); $state = 'timeout'
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 400
    if (-not (Test-Path $log)) { continue }
    if (Select-String -Path $log -Pattern 'GAME_EXIT=' -Quiet) { $state = 'the game exited before the campaign'; break }
    if (Select-String -Path $log -Pattern $Until -SimpleMatch -Quiet) { $state = 'campaign'; break }
}
"state=$state"
if ($state -ne 'campaign') { exit 1 }
$leaf = Split-Path -Leaf $project
$game = Get-CimInstance Win32_Process | Where-Object {
    $_.Name -like 'Godot_v*' -and $_.Name -notlike '*_console.exe' -and $_.CommandLine -like "*$leaf*" -and $_.CommandLine -like '*--verify-build*'
} | Select-Object -First 1
if (-not $game) { 'the game process was not found'; exit 1 }
"game pid=$($game.ProcessId) working set $([math]::Round($game.WorkingSetSize / 1MB)) MB"
dotnet-trace collect -p $game.ProcessId --providers 'Microsoft-Windows-DotNETRuntime:0x1980001:5' --duration ('00:00:00:{0:00}' -f $Seconds) -o $trace 2>&1 | Select-Object -Last 3
"trace exit=$LASTEXITCODE bytes=$(if (Test-Path $trace) { (Get-Item $trace).Length } else { 0 })"
Select-String -Path $log -Pattern 'dof-kernels' | Select-Object -First 1 | ForEach-Object { $_.Line }

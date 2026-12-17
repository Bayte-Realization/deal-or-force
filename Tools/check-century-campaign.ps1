# Requires PowerShell 7; uses prebuilt tools, does not build.
# pwsh -File Tools/check-century-campaign.ps1 -OutputDirectory tmp_logs/qa-1619-42 -Days 73048
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [ValidateRange(1,182622)][int]$Days = 73048,
    [int]$Seed = 42,
    [ValidateSet('1619','1854','1986','2024')][string]$Scenario = '1619',
    [ValidateRange(1,30)][int]$ReplayDays = 3,
    [ValidateRange(1,172800)][int]$TimeoutSeconds = 172800
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dotnet = (Get-Command dotnet -CommandType Application)[0].Source
$bench = (Get-Item (Join-Path $root 'Tools/SimBench/bin/Release/net10.0/SimBench.dll')).FullName
$tests = (Get-Item (Join-Path $root 'Tools/FormableTests/bin/Release/net10.0/FormableTests.dll')).FullName
$out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if (Test-Path -LiteralPath $out) { throw "Output path must be new: $out" }
if (-not (Test-Path -LiteralPath (Split-Path -Parent $out) -PathType Container)) {
    throw 'Create the parent folder before starting the QA run.'
}
# No -Force: never use an existing directory.
$null = New-Item -ItemType Directory -Path $out
$saves = (New-Item -ItemType Directory -Path (Join-Path $out 'checkpoints')).FullName
$resaved = (New-Item -ItemType Directory -Path (Join-Path $out 'roundtrip')).FullName

$manifest = @{
    status = 'running'; started_utc = [datetime]::UtcNow.ToString('o')
    scenario = $Scenario; seed = $Seed; days = $Days; map = 'world_standard'
    replay_days = $ReplayDays; timeout_seconds = $TimeoutSeconds
    simbench_sha256 = (Get-FileHash -LiteralPath $bench).Hash
    formable_sha256 = (Get-FileHash -LiteralPath $tests).Hash
}
# One deadline for all phases.
$deadline = [Diagnostics.Stopwatch]::StartNew()
$manifestFile = Join-Path $out 'result.json'
function Save-Manifest { $manifest | ConvertTo-Json | Set-Content -LiteralPath $manifestFile -Encoding utf8NoBOM }
Save-Manifest

function Invoke-Qa([string]$label, [string[]]$command, [hashtable]$environment = @{}) {
    $stdoutPath = Join-Path $out "$label.stdout.log"
    $stderrPath = Join-Path $out "$label.stderr.log"
    $info = [Diagnostics.ProcessStartInfo]::new($dotnet)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WorkingDirectory = $root
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    foreach ($arg in $command) { [void]$info.ArgumentList.Add($arg) }
    foreach ($entry in $environment.GetEnumerator()) { $info.Environment[$entry.Key] = $entry.Value }
    $remainingMs = [Math]::Floor(1000 * ($TimeoutSeconds - $deadline.Elapsed.TotalSeconds))
    if ($remainingMs -le 0) { throw "QA timeout before $label" }
    $p = [Diagnostics.Process]::new()
    $p.StartInfo = $info
    $stdout = [IO.File]::Open($stdoutPath, 'CreateNew', 'Write', 'Read')
    $stderr = [IO.File]::Open($stderrPath, 'CreateNew', 'Write', 'Read')
    try {
        if (-not $p.Start()) { throw "Could not start $label" }
        $so = $p.StandardOutput.BaseStream.CopyToAsync($stdout)
        $se = $p.StandardError.BaseStream.CopyToAsync($stderr)
        $timedOut = -not $p.WaitForExit([int]$remainingMs)
        if ($timedOut -and -not $p.HasExited) { $p.Kill(); $p.WaitForExit() }
        $so.GetAwaiter().GetResult()
        $se.GetAwaiter().GetResult()
        if ($timedOut) { throw "QA timeout at $label; only owned PID $($p.Id) was eligible for termination" }
        if ($p.ExitCode -ne 0) { throw "$label exited $($p.ExitCode): see dedicated stdout/stderr logs" }
    } finally {
        $stdout.Dispose(); $stderr.Dispose(); $p.Dispose()
    }
    return $stdoutPath
}

function Require-Line([string]$path, [string]$pattern, [string]$why) {
    $hits = @(Select-String -LiteralPath $path -Pattern $pattern)
    if ($hits.Count -ne 1) { throw "$why (expected one matching line, found $($hits.Count))" }
    return $hits[0].Matches[0]
}

try {
    $base = @($bench, "$Days", "$Seed", '--scenario', $Scenario, '--map-pack', 'world_standard')
    # Aging checks advancement each day, and keeps one save per 365 days.
    # A final partial-year save replaces only our own last QA slot.
    $aging = Invoke-Qa 'aging' ($base + '--aging') @{
        DOF_AGING_CSV = (Join-Path $out 'aging.csv')
        DOF_AGING_SAVES = $saves
    }
    $match = Require-Line $aging '^AGING_FINGERPRINT (\d+)$' 'Missing final long-run fingerprint'
    $manifest['aging_fingerprint_decimal'] = $match.Groups[1].Value
    $null = Require-Line $aging "^YEAR to day $($Days):" 'Aging did not reach the requested offset'
    $slot = "aged_$([int][Math]::Floor($Days / 365))y"
    $checkpoint = (Get-Item -LiteralPath (Join-Path $saves "$slot.dofsave")).FullName
    $manifest['checkpoint_file'] = "checkpoints/$slot.dofsave"
    $manifest['checkpoint_sha256'] = (Get-FileHash -LiteralPath $checkpoint).Hash

    # At exactly 200 Gregorian years, aged_100y and the final slot are distinct.
    # Require a full extra 365-day window: a final partial window otherwise reuses
    # its own same-named slot, which would not independently test an earlier save.
    if ([Math]::Floor($Days / 365) -gt 100) {
        $mid = (Get-Item -LiteralPath (Join-Path $saves 'aged_100y.dofsave')).FullName
        $midSha = (Get-FileHash -LiteralPath $mid).Hash
        $midLog = Invoke-Qa 'replay-intermediate' @($tests, '--replay-save', $mid, "$ReplayDays")
        $null = Require-Line $midLog '^REPLAY_LOADED day=36500\b' 'Could not load the independent 100-year checkpoint'
        $null = Require-Line $midLog "^REPLAY_OK days=$ReplayDays day=$([int]36500 + $ReplayDays)\b" 'Intermediate replay did not advance to the requested day'
        $m = Require-Line $midLog '^REPLAY_FINGERPRINT ([A-Fa-f0-9]+)$' 'Missing intermediate replay fingerprint'
        if ((Get-FileHash -LiteralPath $mid).Hash -ne $midSha) { throw 'The intermediate checkpoint was unexpectedly modified' }
        $manifest['intermediate'] = @{
            checkpoint_file = 'checkpoints/aged_100y.dofsave'
            checkpoint_day = 36500
            checkpoint_sha256 = $midSha
            replay_fingerprint_hex = $m.Groups[1].Value
        }
    }

    $round = Invoke-Qa 'roundtrip' ($base + @('--resave', $saves, $slot, $resaved))
    $m = Require-Line $round 'resave: reloaded .*fingerprint ([A-Fa-f0-9]+) -> ([A-Fa-f0-9]+) SAME' 'Checkpoint resave failed'
    if ($m.Groups[1].Value -ne ('{0:X16}' -f [uint64]$manifest['aging_fingerprint_decimal'])) {
        throw 'Final advancing-world fingerprint and a separate process reading its checkpoint differ'
    }
    $manifest['roundtrip_fingerprint_hex'] = $m.Groups[2].Value

    $fingerprints = foreach ($entry in @(
        @{ Name = 'replay-original'; File = $checkpoint }
        @{ Name = 'replay-resaved'; File = (Join-Path $resaved 'resaved.dofsave') }
    )) {
        $replay = Invoke-Qa $entry.Name @($tests, '--replay-save', $entry.File, "$ReplayDays")
        $null = Require-Line $replay "^REPLAY_OK days=$ReplayDays day=$($Days + $ReplayDays)\b" 'Replay did not advance to the requested day'
        $m = Require-Line $replay '^REPLAY_FINGERPRINT ([A-Fa-f0-9]+)$' 'Missing replay fingerprint'
        $m.Groups[1].Value
    }
    if ($fingerprints[0] -ne $fingerprints[1]) { throw 'Original and resaved fixtures diverged after advancing the same number of days' }
    if ((Get-FileHash -LiteralPath $checkpoint).Hash -ne $manifest['checkpoint_sha256']) {
        throw 'The input checkpoint was unexpectedly modified after aging completed'
    }
    if ((Get-FileHash -LiteralPath $bench).Hash -ne $manifest['simbench_sha256'] -or
        (Get-FileHash -LiteralPath $tests).Hash -ne $manifest['formable_sha256']) {
        throw 'A prebuilt tool changed during QA. Pin the tool binaries for a comparable run.'
    }
    $manifest['replay_fingerprint_hex'] = $fingerprints[0]
    $manifest['status'] = 'passed'
    "PASS age=$Days scenario=$Scenario seed=$Seed replay=$ReplayDays evidence=$out"
} catch {
    $manifest['status'] = 'failed'
    $manifest['error'] = $_.Exception.Message
    throw
} finally {
    $manifest['finished_utc'] = [datetime]::UtcNow.ToString('o')
    Save-Manifest
}

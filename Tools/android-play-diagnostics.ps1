#requires -Version 5.1
<#
Read-only Play startup observation for Deal or Force. No app launch, logcat,
device writes or network services. Only allowlisted summaries go to stdout.
Run -SelfTest to exercise the parsers without locating or invoking adb.
#>
[CmdletBinding()]
param(
    [switch]$SelfTest,
    [ValidateRange(5,300)][int]$Seconds = 40,
    [ValidateRange(200,5000)][int]$IntervalMs = 500,
    [string]$AdbPath = 'adb.exe'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$package = 'com.bayterealization.dealorforce'
$escaped = [regex]::Escape($package)
$play = 'com.android.vending'
$stages = @('overlay_enter_tree','overlay_ready','boot_entry_ready','boot_frame_drawn','boot_draw_timeout',
    'bootstrap_start','bootstrap_fast_skip','bootstrap_pack_missing','bootstrap_low_storage','bootstrap_extract_start','extract_complete',
    'prime_catalogs_start','prime_catalogs_done','bootstrap_ready','bootstrap_done','bootstrap_failed',
    'launch_main_menu','main_menu_ready_start','menu_globe_ready_start','menu_globe_ready_done',
    'main_menu_ready_done','compat_shader_prewarm_start','compat_shader_prewarm_done',
    'session_transition','menu_enter_campaign','os_memory_warning','app_paused','app_resumed','app_focus_in','app_focus_out')
$reasons = @('UNKNOWN','EXIT_SELF','SIGNALED','LOW_MEMORY','CRASH','CRASH_NATIVE','ANR',
    'INITIALIZATION_FAILURE','PERMISSION_CHANGE','EXCESSIVE_RESOURCE_USAGE','USER_REQUESTED',
    'USER_STOPPED','DEPENDENCY_DIED','OTHER','FREEZER','PACKAGE_STATE_CHANGE','PACKAGE_UPDATED')

function Get-TransportNumber([string]$Text) {
    $rows = @($Text -split '\r?\n' | Where-Object { $_.Trim() -and $_ -notmatch '^List of devices attached' })
    if ($rows.Count -eq 1 -and $rows[0] -cmatch '^(?!emulator-)[A-Za-z0-9_-]+\s+device\s+.*?\btransport_id:([0-9]{1,9})\s*$') {
        return $Matches[1]
    }
    return ''
}

function Get-PackageSummary([string]$Text) {
    $code = $version = $installer = $api = 'UNKNOWN'
    if ($Text -cmatch '(?m)^\s*versionCode=([0-9]{1,10})(?=\s|$)') { $code = $Matches[1] }
    if ($Text -cmatch '(?m)^[ \t]*versionName=([0-9]{1,4}(?:\.[0-9]{1,5}){1,4})\s*$') { $version = $Matches[1] }
    if ($Text -cmatch '(?m)^[ \t]*installerPackageName=([a-zA-Z0-9_.]+)\s*$' -or
        $Text -cmatch "(?m)^package:$escaped\s+installer=([a-zA-Z0-9_.]+)\s*$") {
        $installer = if ($Matches[1] -ceq $play) { 'PLAY' } elseif ($Matches[1] -eq 'null') { 'NONE' } else { 'OTHER' }
    }
    if ($Text -cmatch '(?m)^([0-9]{1,3})\r?$') { $api = $Matches[1] }
    return "versionCode=$code versionName=$version installer=$installer api=$api"
}

function Get-ForegroundKind([string]$Text, [string]$Field) {
    if ($Text -cnotmatch "(?m)^[ \t]*(?:$Field)\s*[:=]\s*([^\r\n]+)") { return 'UNKNOWN' }
    $entry = $Matches[1]
    if ($entry -cmatch "(?:^|\s)$escaped(?=/|\s|\}|$)") { return 'GAME' }
    if ($entry -cmatch '(?:^|\s)com\.android\.vending(?=/|\s|\}|$)') { return 'PLAY' }
    if ($entry.Trim() -in @('null','none','')) { return 'NONE' }
    return 'OTHER'
}

function Get-SampleSummary([string]$Text) {
    $processId = 'UNKNOWN'
    if ($Text -cmatch '\A\s*([1-9][0-9]{0,6})\s+PID_RC=0\b') { $processId = $Matches[1] }
    elseif ($Text -cmatch '\A\s*PID_RC=1\b') { $processId = 'ABSENT' }
    $window = Get-ForegroundKind $Text 'mCurrentFocus'
    $activity = Get-ForegroundKind $Text 'topResumedActivity|mResumedActivity'
    if ($activity -eq 'UNKNOWN') { $activity = Get-ForegroundKind $Text 'mFocusedApp' }
    return "pid=$processId window=$window activity=$activity"
}

function Get-ExitRows([string]$Text) {
    # Exact main process only. Ignore descriptions, UID, user, traces and raw times.
    $parts = [regex]::Split($Text, '(?m)^[ \t]*ApplicationExitInfo\s*#[0-9]+\s*:\s*')
    for ($i = 1; $i -lt $parts.Count; $i++) {
        $part = ($parts[$i] -split '(?:description|trace|state)=',2)[0]
        if ($part -cnotmatch "(?:^|\s)process=$escaped(?=\s|$)") { continue }
        if ($part -cnotmatch '\bpid=([1-9][0-9]{0,6})\b') { continue }
        $processId = $Matches[1]
        if ($part -cnotmatch '\breason=([0-9]{1,3})\b') { continue }
        $number = [int]$Matches[1]
        $reason = if ($number -lt $reasons.Count) { $reasons[$number] } else { 'UNMAPPED' }
        $status = $sub = $stamp = '-'
        if ($part -cmatch '\bstatus=(-?[0-9]{1,4})\b') { $status = $Matches[1] }
        if ($part -cmatch '\bsubreason=([0-9]{1,4})\b') { $sub = $Matches[1] }
        if ($part -cmatch '\btimestamp=([0-9:. -]{10,28})') { $stamp = $Matches[1].Trim() }
        $summary = "pid=$processId reason=$number-$reason subreason=$sub status=$status"
        [pscustomobject]@{ Key="$stamp|$summary"; Line=$summary }
    }
}

function Get-BootSummary([string]$Text) {
    foreach ($line in ($Text -split '\r?\n')) {
        if ($line -cnotmatch '^\[[0-9-]{10} [0-9:.]{12}Z \+([0-9]{1,12})ms t=[0-9]+ [^]\r\n]{1,120}\] ([a-z_]{1,48})(?::|$)') { continue }
        $elapsed = $Matches[1]; $stage = $Matches[2]
        if ($stage -cnotin $stages) { continue }
        $suffix = ''
        if ($line -cmatch '\bpid=([1-9][0-9]{0,6})\s+mono_ms=[0-9]+\]') { $suffix = " pid=$($Matches[1])" }
        if ($stage -eq 'bootstrap_start' -and $line -cmatch '\] bootstrap_start: expected=([0-9]{1,3}(?:\.[0-9]{1,4}){3}-[0-9a-fA-F]{8})(?:\b|_)') {
            $suffix += " data=$($Matches[1])"
        }
        "t_ms=$elapsed stage=$stage$suffix"
    }
}

function Invoke-LocalAdb([string]$Command) {
    $proc = New-Object System.Diagnostics.Process
    try {
        $start = $proc.StartInfo
        $start.FileName = $script:adb
        $start.Arguments = $Command
        $start.UseShellExecute = $false
        $start.CreateNoWindow = $true
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        foreach ($key in @('ADB_SERVER_SOCKET','ANDROID_ADB_SERVER_ADDRESS','ANDROID_ADB_SERVER_PORT','ANDROID_SERIAL')) {
            $start.EnvironmentVariables.Remove($key)
        }
        [void]$proc.Start()
        $out = $proc.StandardOutput.ReadToEndAsync()
        $err = $proc.StandardError.ReadToEndAsync()
        if (-not $proc.WaitForExit(6500)) { $proc.Kill(); return '' }
        if ($proc.ExitCode -ne 0 -or -not $out.Wait(1000)) { return '' }
        return $out.Result
    } catch { return '' } finally { $proc.Dispose() }
}

function Read-Phone([string]$Command) {
    # Commands below are fixed literals. Only the validated numeric transport selects a device.
    return Invoke-LocalAdb ('-t ' + $script:transport + ' shell "' + $Command + '"')
}

function Test-DiagnosticParsers {
    $one = "List of devices attached\nTEST_SERIAL device product:secret transport_id:42".Replace('\n',[Environment]::NewLine)
    if ((Get-TransportNumber $one) -ne '42' -or (Get-TransportNumber ($one + [Environment]::NewLine + 'BAD unauthorized')) -or
        (Get-TransportNumber 'BAD unauthorized transport_id:4') -or (Get-TransportNumber '1.2.3.4:55 device transport_id:1')) { throw 'device' }
    $info = Get-PackageSummary (@('35','versionCode=46 minSdk=24','versionName=0.11.8.10',"installerPackageName=$play",'path=/private/secret') -join [Environment]::NewLine)
    if ($info -ne 'versionCode=46 versionName=0.11.8.10 installer=PLAY api=35') { throw 'info' }
    $sample = @('15432','PID_RC=0',"mCurrentFocus=Window{abc u0 $package/.Secret}","topResumedActivity=ActivityRecord{a u0 $play/.Secret t3}") -join [Environment]::NewLine
    if ((Get-SampleSummary $sample) -ne 'pid=15432 window=GAME activity=PLAY') { throw 'foreground' }
    if ((Get-SampleSummary ($sample.Replace($package,$play))) -ne 'pid=15432 window=PLAY activity=PLAY') { throw 'play' }
    $other = Get-SampleSummary (@('PID_RC=1',"mCurrentFocus=Window{a u0 $package.fake/secret}",'mFocusedApp=null') -join [Environment]::NewLine)
    if ($other -ne 'pid=ABSENT window=OTHER activity=NONE') { throw 'other' }
    $exits = @('ApplicationExitInfo #0:',"timestamp=2026-10-11 12:13:14.999 pid=82 realUid=12345 process=$package reason=5 (native) subreason=0 status=11 description=/private/secret",
        'ApplicationExitInfo #1:',"pid=12 process=$package.fake reason=3 status=1") -join [Environment]::NewLine
    $rows = @(Get-ExitRows $exits)
    if ($rows.Count -ne 1 -or $rows[0].Line -ne 'pid=82 reason=5-CRASH_NATIVE subreason=0 status=11') { throw 'exit-info' }
    $prefix = '[2026-10-11 12:13:14.999Z +120ms t=1 gc=5.9MB nat=1.7MB] '
    $trace = @(Get-BootSummary ((@(($prefix+'bootstrap_start: expected=0.11.8.10-48aee650-secret'),($prefix+'main_menu_ready_done: secret'),($prefix+'private: secret'),'secret') -join [Environment]::NewLine)))
    if (($trace -join '|') -ne 't_ms=120 stage=bootstrap_start data=0.11.8.10-48aee650|t_ms=120 stage=main_menu_ready_done') { throw 'boot' }
    $line = '[2026-12-21 01:05:18.888Z +501ms t=1 gc=30.7MB nat=1.6MB pid=4321 mono_ms=9555] '
    $events = @(Get-BootSummary (($line+'app_focus_out: private') + [Environment]::NewLine + ($line+'boot_frame_drawn')))
    if (($events -join '|') -ne 't_ms=501 stage=app_focus_out pid=4321|t_ms=501 stage=boot_frame_drawn pid=4321') { throw 'focus' }
    'SELFTEST PASS device-filter package focus PID exit-info boot privacy'
}

try {
    if ($SelfTest) { Test-DiagnosticParsers; exit 0 }
    $adb = (Get-Command -Name $AdbPath -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    if ([IO.Path]::GetFileName($adb) -ine 'adb.exe') { throw 'adb' }
    $transport = Get-TransportNumber (Invoke-LocalAdb 'devices -l')
    if (-not $transport -or (Invoke-LocalAdb '-d get-state').Trim() -ne 'device') {
        'STOP expected_one_authorized_usb_device'; exit 2
    }
    $meta = Read-Phone ("getprop ro.build.version.sdk; dumpsys package $package | grep -E '^[[:space:]]*(versionName|versionCode|installerPackageName)='; pm list packages -i $package")
    if ($meta -cnotmatch "(?m)^package:$escaped(?:\s|$)") { 'STOP package_or_adb_unavailable'; exit 3 }
    "target=$package"
    Get-PackageSummary $meta
    $exitCommand = "dumpsys activity exit-info $package"
    $before = Read-Phone $exitCommand
    $old = @(Get-ExitRows $before)
    $seen = @{}
    foreach ($row in $old) { $seen[$row.Key] = $true }
    if ($old.Count -eq 0) { 'EXIT_BEFORE none_or_unavailable' }
    foreach ($row in ($old | Select-Object -First 3)) { "EXIT_BEFORE $($row.Line)" }
    $probe = 'pidof ' + $package + '; echo PID_RC=$?; dumpsys window displays | grep -E ''mCurrentFocus=|mFocusedApp=''; dumpsys activity activities | grep -E ''topResumedActivity[=:]|mResumedActivity[=:]''; echo SAMPLE_END'
    "OBSERVE seconds=$Seconds interval_ms=$IntervalMs"
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $last = ''; $count = 0; $changes = 0
    while ($timer.Elapsed.TotalSeconds -lt $Seconds) {
        $at = $timer.ElapsedMilliseconds
        $sample = Read-Phone $probe
        if ($sample -notmatch '(?m)^SAMPLE_END\s*$') { 'STOP read_failed_or_disconnected'; exit 4 }
        $state = Get-SampleSummary $sample
        $count++
        if ($state -cne $last) {
            if ($last) { $changes++ }
            "OBS t_ms=$at span_ms=$($timer.ElapsedMilliseconds-$at) $state"
            $last = $state
        }
        $pause = $IntervalMs - ($timer.ElapsedMilliseconds-$at)
        if ($pause -gt 0) { Start-Sleep -Milliseconds $pause }
    }
    "END t_ms=$($timer.ElapsedMilliseconds) samples=$count changes=$changes"
    $after = Read-Phone $exitCommand
    $new = @(Get-ExitRows $after | Where-Object { -not $seen.ContainsKey($_.Key) })
    if ($after -notmatch 'ApplicationExitInfo|ACTIVITY MANAGER PROCESS EXIT INFO') { 'EXIT_AFTER unavailable' }
    elseif (!$new.Count) { 'EXIT_AFTER no_new_parsed_record' }
    foreach ($row in ($new | Select-Object -First 8)) { "EXIT_AFTER $($row.Line)" }
    foreach ($suffix in @('','/Documents')) {
        $dir = "/sdcard/Android/data/$package/files$suffix/logs"
        $location = if ($suffix) { 'DOCUMENTS' } else { 'FILES' }
        foreach ($name in @('boot_trace.txt','boot_trace.prev.txt')) {
            $which = if ($name -eq 'boot_trace.txt') { 'CURRENT' } else { 'PREVIOUS' }
            $data = Read-Phone ("grep -E '\] (" + ($stages -join '|') + ")(:|$)' $dir/$name 2>/dev/null")
            $marks = @(Get-BootSummary $data)
            if (!$marks.Count) { "BOOT $location $which no_markers_or_unavailable"; continue }
            foreach ($mark in ($marks | Select-Object -Last 28)) { "BOOT $location $which $mark" }
        }
    }
} catch {
    if ($SelfTest) { "SELFTEST FAIL line=$($_.InvocationInfo.ScriptLineNumber)" }
    else { 'STOP local_adb_or_read_error' }
    exit 1
}

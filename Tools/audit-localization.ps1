# Audit the translation tables for the mistakes that are invisible until a player sees them.
#
#     powershell -ExecutionPolicy Bypass -File Tools\audit-localization.ps1
#     powershell -ExecutionPolicy Bypass -File Tools\audit-localization.ps1 -Fail
#     powershell -ExecutionPolicy Bypass -File Tools\audit-localization.ps1 -Language russian,french -Fail
#     powershell -ExecutionPolicy Bypass -File Tools\audit-localization.ps1 -Fail -Complete russian
#
# Every language folder in game/localization is read (or the ones -Language names) and set
# against English. Four counts per language, because they are the ways a table goes wrong
# quietly:
#
#   1. Missing: English keys the language has no line for. The player reads those in English -
#      the game's fallback - so a missing line is an unfinished translation, not a fault, and a
#      language that has only its `_language.json` yet is simply 100% missing.
#   2. The same key translated twice, differently, in two files. The tables load in file order
#      and the last one wins, so "Refuse" can read one way in the movement panel and another in
#      the army panel - same button, two words, no error anywhere. 610 such keys were found the
#      first time this ran.
#   3. A placeholder mismatch: the English line says {0} and the translation drops it, so the
#      number or the name disappears from the sentence - or asks for {2} the English never passes.
#      Compared with the English line (its value; the key where English has no row), by index, so
#      {0:N1} and {0} are the same argument.
#   4. An empty value, which the loader treats as untranslated and shows in English - a line
#      somebody meant to write and did not.
#
# -Fail exits non-zero on 2, 3 and 4 in any language (2 is listed but not failed for English,
# whose later files correct earlier ones on purpose). Missing lines fail only for the languages
# -Complete names (with -Fail): an incomplete language is work in progress, and a gate that
# failed on it would fail on every language the day its folder is created.
#
# Case-sensitive throughout. `Market` and `MARKET` are two different source strings in this game
# (headings force capitals themselves), and a case-insensitive comparison reported 765 phantom
# duplicates before this file learned the difference.
param([switch]$Fail, [string[]]$Language = @(), [string[]]$Complete = @(), [switch]$NoReports)

$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$localization = Join-Path $project 'game\localization'
if (-not (Test-Path -LiteralPath $localization)) { throw "no tables at $localization" }

$pair = [regex]'"((?:[^"\\]|\\.)*)"\s*:\s*"((?:[^"\\]|\\.)*)"'
$slot = [regex]'(?<!\{)\{(\d+)(?:[,:][^{}]*)?\}'

function Read-Tables([string]$folder) {
    # key -> @{ File; Value }, file-name order, plus every second spelling of a key.
    $seen = [System.Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
    $conflicts = [System.Collections.Generic.List[object]]::new()
    $files = @(Get-ChildItem -LiteralPath $folder -Filter *.json -File |
        Where-Object { $_.BaseName -ne '_language' } | Sort-Object Name)
    foreach ($file in $files) {
        $text = [IO.File]::ReadAllText($file.FullName, [Text.Encoding]::UTF8)
        foreach ($match in $pair.Matches($text)) {
            $key = $match.Groups[1].Value
            $value = $match.Groups[2].Value
            if ($key.Trim().Length -eq 0) { continue }
            if ($seen.ContainsKey($key)) {
                $first = $seen[$key]
                if ($first.Value -cne $value) {
                    $conflicts.Add([pscustomobject]@{
                        Key = $key; First = $first.File; FirstValue = $first.Value
                        Second = $file.Name; SecondValue = $value
                    })
                }
                $seen[$key] = @{ File = $file.Name; Value = $value }
            } else {
                $seen[$key] = @{ File = $file.Name; Value = $value }
            }
        }
    }
    [pscustomobject]@{ Rows = $seen; Conflicts = $conflicts; Files = $files.Count }
}

function Slots([string]$text) {
    $set = [System.Collections.Generic.SortedSet[int]]::new()
    foreach ($m in $slot.Matches($text)) { [void]$set.Add([int]$m.Groups[1].Value) }
    ,$set
}

$english = Read-Tables (Join-Path $localization 'english')
$englishKeys = @($english.Rows.Keys | Where-Object { -not $_.StartsWith('language.') })

$folders = Get-ChildItem -LiteralPath $localization -Directory | Sort-Object Name
if ($Language.Count -gt 0) {
    $wanted = $Language | ForEach-Object { $_.Split(',') } | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ }
    $folders = $folders | Where-Object { $wanted -contains $_.Name.ToLowerInvariant() }
    $unknown = $wanted | Where-Object { -not (Test-Path -LiteralPath (Join-Path $localization $_)) }
    if ($unknown) { throw "no language folder for: $($unknown -join ', ')" }
}
$mustBeComplete = $Complete | ForEach-Object { $_.Split(',') } | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ }

$summary = @()
$allConflicts = @()
$allPlaceholders = @()
$allEmpty = @()
$failures = 0

foreach ($folder in $folders) {
    $id = $folder.Name
    $tables = if ($id -eq 'english') { $english } else { Read-Tables $folder.FullName }
    $placeholders = @()
    $empty = @()
    foreach ($entry in $tables.Rows.GetEnumerator()) {
        $key = $entry.Key
        $value = $entry.Value.Value
        if ($value.Trim().Length -eq 0) { $empty += [pscustomobject]@{ Language = $id; Key = $key; File = $entry.Value.File } }
        if ($id -eq 'english' -or $key.StartsWith('language.')) { continue }
        $source = if ($english.Rows.ContainsKey($key)) { $english.Rows[$key].Value } else { $key }
        $want = Slots $source
        if ($want.Count -eq 0) { continue }
        $have = Slots $value
        $missingSlots = @($want | Where-Object { -not $have.Contains($_) })
        $extraSlots = @($have | Where-Object { -not $want.Contains($_) })
        if ($value.Trim().Length -gt 0 -and ($missingSlots.Count -gt 0 -or $extraSlots.Count -gt 0)) {
            $placeholders += [pscustomobject]@{
                Language = $id; Key = $key; File = $entry.Value.File
                Missing = (($missingSlots | ForEach-Object { "{$_}" }) -join ',')
                Extra = (($extraSlots | ForEach-Object { "{$_}" }) -join ',')
            }
        }
    }
    $descriptorFile = Join-Path $folder.FullName '_language.json'
    $descriptor = Test-Path -LiteralPath $descriptorFile
    # The loader allows these legacy table values to come from the language descriptor.
    # Require the actual field; the presence of a descriptor alone is not translations.
    $descriptorKeys = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    if ($descriptor) {
        $legacyFields = @{ native_name = 'language.name'; culture = 'language.culture'; plural = 'language.plural' }
        foreach ($match in $pair.Matches([IO.File]::ReadAllText($descriptorFile, [Text.Encoding]::UTF8))) {
            $field = $match.Groups[1].Value
            if ($legacyFields.ContainsKey($field) -and $match.Groups[2].Value.Trim().Length -gt 0) {
                [void]$descriptorKeys.Add($legacyFields[$field])
            }
        }
    }
    $missing = if ($id -eq 'english') { 0 } else { @($englishKeys | Where-Object { -not $tables.Rows.ContainsKey($_) -and -not $descriptorKeys.Contains($_) }).Count }
    $covered = if ($englishKeys.Count -gt 0) { 100.0 * ($englishKeys.Count - $missing) / $englishKeys.Count } else { 100.0 }
    $conflictCount = $tables.Conflicts.Count

    # English is the source: a later English file overriding an earlier one (zz_395 putting
    # "Copenhagen" over "Kobenhavn") is a correction made on purpose, so it is listed, not failed.
    $errors = $(if ($id -eq 'english') { 0 } else { $conflictCount }) + $placeholders.Count + $empty.Count
    $incompleteFails = ($mustBeComplete -contains $id.ToLowerInvariant()) -and $missing -gt 0
    if ($errors -gt 0 -or $incompleteFails) { $failures++ }
    $colour = if ($errors -gt 0) { 'Yellow' } elseif ($incompleteFails) { 'Yellow' } elseif ($missing -gt 0) { 'Gray' } else { 'Green' }
    Write-Host ("{0,-20} {1,6} entries in {2,3} files  covered {3,5:0.0}%  missing {4,6}  twice {5}  placeholders {6}  empty {7}{8}" -f `
        $id, $tables.Rows.Count, $tables.Files, $covered, $missing, $conflictCount, $placeholders.Count, $empty.Count,
        $(if ($descriptor) { '' } else { '  (no _language.json)' })) -ForegroundColor $colour

    $summary += [pscustomobject]@{
        Language = $id; Entries = $tables.Rows.Count; Files = $tables.Files; Missing = $missing
        Covered = [math]::Round($covered, 1); TranslatedTwice = $conflictCount
        Placeholders = $placeholders.Count; Empty = $empty.Count; Descriptor = $descriptor
    }
    $allConflicts += $tables.Conflicts | ForEach-Object { $_ | Add-Member -NotePropertyName Language -NotePropertyValue $id -PassThru }
    $allPlaceholders += $placeholders
    $allEmpty += $empty
}

if (-not $NoReports) {
$logs = Join-Path $project 'tmp_logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$allConflicts | Export-Csv -NoTypeInformation -Encoding utf8 -Path (Join-Path $logs 'localization-audit.csv')
$summary | Export-Csv -NoTypeInformation -Encoding utf8 -Path (Join-Path $logs 'localization-coverage.csv')
$allPlaceholders + $allEmpty | Export-Csv -NoTypeInformation -Encoding utf8 -Path (Join-Path $logs 'localization-problems.csv')
Write-Host ("  English has {0} keys to translate; lists in tmp_logs\localization-audit.csv (translated twice), " -f $englishKeys.Count +
    "localization-problems.csv (placeholders, empty), localization-coverage.csv") -ForegroundColor DarkGray

} else {
    Write-Host ("  English has {0} keys; reports not written." -f $englishKeys.Count) -ForegroundColor DarkGray
}

foreach ($row in $allConflicts | Select-Object -First 5) {
    Write-Host ("    {0}: {1}" -f $row.Language, $row.Key) -ForegroundColor DarkGray
    Write-Host ("      {0}: {1}" -f $row.First, $row.FirstValue) -ForegroundColor DarkGray
    Write-Host ("      {0}: {1}" -f $row.Second, $row.SecondValue) -ForegroundColor DarkGray
}
foreach ($row in $allPlaceholders | Select-Object -First 5) {
    Write-Host ("    {0}: {1} ({2}) missing {3} extra {4}" -f $row.Language, $row.Key, $row.File, $row.Missing, $row.Extra) -ForegroundColor DarkGray
}

if ($Fail -and $failures -gt 0) {
    throw "$failures language(s) with problems: translated twice $($allConflicts.Count), placeholders $($allPlaceholders.Count), empty $($allEmpty.Count)" +
        $(if ($mustBeComplete) { ", or missing lines in a language -Complete names ($($mustBeComplete -join ', '))" } else { '' })
}

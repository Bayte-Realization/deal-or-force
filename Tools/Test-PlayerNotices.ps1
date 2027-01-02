$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'PlayerNotices.ps1')
. (Join-Path $PSScriptRoot 'LauncherChecks.ps1')
$project = Split-Path -Parent $PSScriptRoot
$testRoot = Join-Path $project ('build/.notice-tests-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
function Assert-Notice([bool]$Condition, [string]$Caption) {
    if (-not $Condition) { throw $Caption }
    Write-Host "PASS $Caption"
}
function Assert-CumulativeNotes([string]$Archive, [string]$Language, [string]$Earlier, [string]$Later) {
    $previous = [IO.File]::ReadAllLines((Join-Path $Archive "CHANGELOG_${Earlier}_$Language.md"))
    $body = ($previous | Select-Object -Skip 1) -join "`n"
    $complete = [IO.File]::ReadAllLines((Join-Path $Archive "CHANGELOG_${Later}_$Language.md")) -join "`n"
    Assert-Notice ($complete.Contains($body)) "$Language $Later retains all $Earlier entries under the new title"
}
function Assert-HistoricalCredits([string]$Copy, [string]$Root) {
    Assert-Notice ($Copy.Contains('© ESA 2010 and UCLouvain')) 'map attribution retained'
    Assert-Notice ($Copy.Contains('World Urbanization Prospects')) 'urbanisation data credited'
    Assert-Notice ($Copy.Contains('UNESCO Institute for Statistics')) 'literacy data credited'
    foreach ($file in @('game/common/flag_pictures/CREDITS.md','game/scenarios/_eras/modern_history/sources_and_licenses.csv')) {
        Assert-Notice ($Copy.Contains($file)) "shipped credit reference $file"
        Assert-Notice (Test-Path -LiteralPath (Join-Path $Root $file) -PathType Leaf) "credit source exists $file"
    }
}
$sourceHash = (Get-FileHash (Join-Path $project 'README.md')).Hash
foreach ($notice in @('README.md', 'README.ru.md', 'LICENSE-EXCEPTIONS.md')) {
    Copy-Item -LiteralPath (Join-Path $project $notice) -Destination $testRoot
}
Write-PlayerNotices $project $testRoot
$path = Join-Path $testRoot 'THIRD_PARTY_NOTICES.md'
$actual = [IO.File]::ReadAllText($path)
Assert-HistoricalCredits $actual $project
Assert-Notice ($actual.Contains('Distribute that file alongside') -and $actual.Contains('Keep the credited licence on adaptations')) 'flag attribution instructions retained'
Assert-Notice ($actual.Contains('(game/gfx/CREDITS.md)') -and (Test-Path -LiteralPath (Join-Path $project 'game/gfx/CREDITS.md') -PathType Leaf)) 'register links resolve from build root'
Assert-Notice ($actual.Trim() -ceq [IO.File]::ReadAllText((Join-Path $project 'game/THIRD_PARTY_NOTICES.md')).Trim()) 'reviewed player register retained in full'
Assert-Notice (-not $actual.Contains('Roman restoration flags') -and -not $actual.Contains('#original-artwork')) 'internal art briefs and broken anchors are not appended'
Assert-Notice ($actual.Contains('Blue Marble') -and $actual.Contains('Natural Earth') -and $actual -match '(?s)### Godot Engine [^#]+MIT License') 'remaining third-party notices retained'
Assert-Notice (-not (Test-Path (Join-Path $testRoot 'licenses'))) 'no licenses directory generated'
Assert-Notice (-not (Test-Path (Join-Path $testRoot 'docs'))) 'no docs directory generated'
Assert-Notice (-not $actual.Contains('## godot-luau-script')) 'native adapter notices omitted when adapter absent'
foreach ($notice in @('README.md', 'README.ru.md', 'LICENSE-EXCEPTIONS.md')) {
    $copy = [IO.File]::ReadAllText((Join-Path $testRoot $notice))
    Assert-Notice ($copy.Contains('THIRD_PARTY_NOTICES.md') -and -not $copy.Contains('docs/THIRD_PARTY_MEDIA.md')) ("build notice link: " + $notice)
}
$firstHash = (Get-FileHash $path).Hash
Write-PlayerNotices $project $testRoot
Assert-Notice ((Get-FileHash $path).Hash -eq $firstHash) 'notices generated deterministically'
New-Item -ItemType File -Path (Join-Path $testRoot 'libluau-script.windows.editor.x86_64.dll') | Out-Null
Write-PlayerNotices $project $testRoot
$actual = [IO.File]::ReadAllText($path)
foreach ($notice in @('LICENSE.txt', 'COPYRIGHT.txt')) {
    Assert-Notice ($actual.Contains([IO.File]::ReadAllText((Join-Path $project "game/extensions/luau/$notice")))) ("opt-in native notice retained: " + $notice)
}
Assert-Notice ((Get-FileHash (Join-Path $project 'README.md')).Hash -eq $sourceHash) 'source README unchanged'

# Personal QA may start with a previous export. Copying must replace its notes,
# and the final folder check must also catch a later prepend or append.
$version = ([xml](Get-Content -LiteralPath (Join-Path $project 'GameVersion.props') -Raw)).Project.PropertyGroup.Version
foreach ($file in @('CHANGELOG.md','CHANGELOG.ru.md')) {
    [IO.File]::WriteAllText((Join-Path $testRoot $file), "## Test R1 · $version")
}
Copy-PlayerChangelogs $project $testRoot
Assert-LauncherReleaseNotes $testRoot
foreach ($file in @('CHANGELOG.md','CHANGELOG.ru.md')) {
    $language = if ($file -eq 'CHANGELOG.md') { 'EN' } else { 'RU' }
    $source = Join-Path $project "docs/CHANGELOG_${version}_$language.md"
    $destination = Join-Path $testRoot $file
    Assert-Notice ((Get-FileHash $source).Hash -eq (Get-FileHash $destination).Hash) "$language replaces old notes"
    $original = [IO.File]::ReadAllText($destination)
    foreach ($bad in @("## Test R2 · $version`n`n$original", "$original`n`n## Test R3 · $version")) {
        [IO.File]::WriteAllText($destination, $bad)
        $blocked = $false
        try { Assert-LauncherReleaseNotes $testRoot }
        catch {
            if ($_.Exception.Message -notlike "$file *") { throw }
            $blocked = $true
        }
        Assert-Notice $blocked "$language blocks stacked build notes"
    }
    Copy-PlayerChangelogs $project $testRoot
}
$history = Join-Path $testRoot 'changelogs'
foreach ($edition in @('0.10.2.0','0.10.2.1','0.10.2.2','0.11.0.0','0.11.8.4','0.11.8.10','0.11.11.5','0.12.2.1','0.12.4.4',$version)) {
    foreach ($lang in @('EN','RU')) {
        $leaf = "CHANGELOG_${edition}_$lang.md"
        $from = Join-Path $project "docs/$leaf"
        $to = Join-Path $history $leaf
        Assert-Notice ((Get-FileHash -LiteralPath $from).Hash -eq (Get-FileHash -LiteralPath $to).Hash) "whole archive entry $leaf"
    }
}
foreach ($lang in @('EN','RU')) {
    $readme = if ($lang -eq 'EN') { 'README.md' } else { 'README.ru.md' }
    $text = [IO.File]::ReadAllText((Join-Path $testRoot $readme))
    Assert-Notice ($text.Contains("](changelogs/CHANGELOG_${version}_$lang.md)")) "$lang readme opens packaged notes"
    Assert-CumulativeNotes $history $lang '0.12.2.1' '0.12.4.4'
    Assert-CumulativeNotes $history $lang '0.12.4.4' '0.12.4.6'
}
Assert-Notice (-not (Test-Path -LiteralPath (Join-Path $testRoot 'docs'))) 'release history excludes developer docs'
$draft = Join-Path $testRoot 'mismatch-fixture'
New-Item -ItemType Directory -Path (Join-Path $draft 'docs'),(Join-Path $draft 'game/changelogs') | Out-Null
$leaf = "CHANGELOG_${version}_EN.md"
Copy-Item -LiteralPath (Join-Path $history $leaf) -Destination (Join-Path $draft 'docs')
[IO.File]::WriteAllText((Join-Path $draft "game/changelogs/$leaf"), "Older text")
$blocked = $false
try { Get-PlayerReleaseNotesFile $draft $version 'EN' | Out-Null }
catch {
    if ($_.Exception.Message -notlike 'In-game and launcher release notes must match*') { throw }
    $blocked = $true
}
Assert-Notice $blocked 'stale in-game copy blocks the build'
$ruPath = Join-Path $testRoot 'CHANGELOG.ru.md'
$otherRelease = [IO.File]::ReadAllText($ruPath).Replace("PortAlpha $version", "PortAlpha $version-preview")
[IO.File]::WriteAllText($ruPath, $otherRelease)
$blocked = $false
try { Assert-LauncherReleaseNotes $testRoot }
catch {
    if ($_.Exception.Message -notlike 'The launcher release titles differ*') { throw }
    $blocked = $true
}
Assert-Notice $blocked 'release title agrees across languages'
Copy-PlayerChangelogs $project $testRoot
Assert-LauncherReleaseNotes $testRoot
Write-Host "Notice packaging checks complete; isolated fixtures: $testRoot"

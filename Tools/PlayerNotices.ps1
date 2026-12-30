# One redistribution register beside the executable, not a licenses/docs directory.
function Write-PlayerNotices([string]$ProjectRoot, [string]$OutputDirectory) {
    $register = Join-Path $ProjectRoot 'game/THIRD_PARTY_NOTICES.md'
    if (-not (Test-Path -LiteralPath $register -PathType Leaf)) {
        throw 'Player redistribution notices are missing.'
    }
    $parts = [Collections.Generic.List[string]]::new()
    # Ship the reviewed player document, not internal art briefs. Original-art provenance
    # stays in docs/art_sources; actual third-party attribution stays in this register/CREDITS.
    $parts.Add([IO.File]::ReadAllText($register))
    if (Get-ChildItem -Path $OutputDirectory -Filter '*luau-script*' -File -ErrorAction SilentlyContinue | Select-Object -First 1) {
        foreach ($notice in @('LICENSE.txt', 'COPYRIGHT.txt')) {
            $source = Join-Path $ProjectRoot "game/extensions/luau/$notice"
            if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
                throw "Native adapter is missing its redistribution notice: $notice"
            }
            $parts.Add("`n## godot-luau-script - $notice`n`n" + [IO.File]::ReadAllText($source))
        }
    }
    [IO.File]::WriteAllText((Join-Path $OutputDirectory 'THIRD_PARTY_NOTICES.md'),
        ($parts -join "`n---`n`n"), [Text.UTF8Encoding]::new($false))
    # These are build copies only. Source README links continue to point at docs/.
    foreach ($notice in @('README.md', 'README.ru.md', 'LICENSE-EXCEPTIONS.md')) {
        $copy = Join-Path $OutputDirectory $notice
        if (Test-Path -LiteralPath $copy -PathType Leaf) {
            $text = [IO.File]::ReadAllText($copy).Replace('docs/THIRD_PARTY_MEDIA.md', 'THIRD_PARTY_NOTICES.md')
            $text = $text -creplace '\]\(docs/(CHANGELOG_0\.(?:10|11|12)\.\d+\.\d+_(?:EN|RU)\.md)\)', '](changelogs/$1)'
            [IO.File]::WriteAllText($copy, $text, [Text.UTF8Encoding]::new($false))
        }
    }
}

function Get-PlayerReleaseNotesFile([string]$ProjectRoot, [string]$Version, [string]$Language) {
    $leaf = "CHANGELOG_${Version}_$Language.md"
    $source = Join-Path $ProjectRoot "docs/$leaf"
    $inGame = Join-Path $ProjectRoot "game/changelogs/$leaf"
    if (-not (Test-Path -LiteralPath $source -PathType Leaf) -or
        [string]::IsNullOrWhiteSpace([IO.File]::ReadAllText($source))) {
        throw "Missing or empty release notes: $source"
    }
    if (-not (Test-Path -LiteralPath $inGame -PathType Leaf) -or
        (Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $inGame).Hash) {
        throw "In-game and launcher release notes must match for $Language."
    }
    return $source
}

# The launcher's "What's new" tab looks for these two names beside the executable.
function Copy-PlayerChangelogs([string]$ProjectRoot, [string]$OutputDirectory) {
    $versionFile = Join-Path $ProjectRoot 'GameVersion.props'
    $version = ([xml](Get-Content -LiteralPath $versionFile -Raw)).Project.PropertyGroup.Version
    $names = [ordered]@{ EN = 'CHANGELOG.md'; RU = 'CHANGELOG.ru.md' }
    $sources = @{}
    foreach ($language in $names.Keys) {
        $sources[$language] = Get-PlayerReleaseNotesFile $ProjectRoot $version $language
    }
    # Export only the bilingual player archive, never the development docs directory.
    $archive = Join-Path $OutputDirectory 'changelogs'
    $notes = @(Get-ChildItem -LiteralPath (Join-Path $ProjectRoot 'docs') -File -Filter 'CHANGELOG_*.md' |
        Where-Object { $_.Name -cmatch '^CHANGELOG_0\.(?:10|11|12)\.\d+\.\d+_(?:EN|RU)\.md$' })
    foreach ($note in $notes) {
        $other = if ($note.Name.EndsWith('_RU.md')) { '_EN.md' } else { '_RU.md' }
        $peer = $note.Name -replace '_(?:EN|RU)\.md$', $other
        if ($notes.Name -cnotcontains $peer -or [string]::IsNullOrWhiteSpace([IO.File]::ReadAllText($note.FullName))) {
            throw "Incomplete release history for $($note.Name). Both languages are required."
        }
    }
    New-Item -Path $archive -ItemType Directory -Force | Out-Null
    foreach ($note in $notes) {
        Copy-Item -LiteralPath $note.FullName -Destination (Join-Path $archive $note.Name)
    }
    foreach ($language in $names.Keys) {
        Copy-Item -LiteralPath $sources[$language] -Destination (Join-Path $OutputDirectory $names[$language])
    }
}

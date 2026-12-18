# The launcher renders these files verbatim. Check the delivered text, including
# incremental QA packages where a previous build's notes may still be present.
function Assert-LauncherReleaseNotes {
    param([Parameter(Mandatory=$true)][string]$Folder)
    $title = $null
    foreach ($name in @('CHANGELOG.md', 'CHANGELOG.ru.md')) {
        $text = [IO.File]::ReadAllText((Join-Path $Folder $name)).Trim()
        $headings = [regex]::Matches($text, '(?m)^[ \t]*#{1,6}[ \t]+[^\r\n]+')
        if (!$headings.Count -or $headings[0].Index -ne 0 -or
            $headings[0].Value -notmatch '^# Deal or Force \u2014 PortAlpha (\d+(?:\.\d+){2,3})') {
            throw "$name must begin with the release title."
        }
        $version = [regex]::Escape($Matches[1])
        if ($null -ne $title -and $title -cne $headings[0].Value.Trim()) {
            throw 'The launcher release titles differ between languages.'
        }
        $title = $headings[0].Value.Trim()
        foreach ($heading in ($headings | Select-Object -Skip 1)) {
            if ($heading.Value -match '^\s*#\s' -or $heading.Value -match "(?<![\d.])$version(?![\d.])") {
                throw "$name repeats a release heading. Group fixes by topic and keep build IDs in BUILD_INFO.json."
            }
        }
    }
}

# Windows build gate. Both executables must be supplied by the same verified package.
function Assert-LauncherFolder {
    param([Parameter(Mandatory=$true)][string]$Folder)
    $info = Get-Content -LiteralPath (Join-Path $Folder 'BUILD_INFO.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $root = [IO.Path]::GetFullPath($Folder).TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
    $mainDll = 'data_DealOrForce_windows_x86_64/DealOrForce.dll'
    $required = @('Deal or Force Launcher.exe','Deal or Force.exe','Deal or Force.pck',
        $mainDll,'data_DealOrForce_windows_x86_64/DealOrForce.Rules.dll')
    foreach ($name in $required) {
        if (!$info.sha256.PSObject.Properties[$name]) { throw "No manifest entry for $name" }
    }
    foreach ($entry in $info.sha256.PSObject.Properties) {
        $name = $entry.Name
        if ([IO.Path]::IsPathRooted($name) -or $name.Contains(':')) { throw "Invalid manifest path: $name" }
        $path = [IO.Path]::GetFullPath([IO.Path]::Combine($root,$name))
        if (!$path.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) { throw "Manifest path leaves build: $name" }
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Required Windows component missing: $name" }
        if (($name -in $required -or $name.EndsWith('.dll')) -and (Get-Item -LiteralPath $path).Length -eq 0) {
            throw "Empty packaged component: $name"
        }
        if ($entry.Value -notmatch '^[a-fA-F0-9]{64}$' -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $entry.Value) {
            throw "Manifest mismatch for $name"
        }
    }
    # For QA, pin the DLL to the independent output of the isolated managed build,
    # even if a stale regular game DLL and its manifest were both substituted.
    if ($info.profile_mode -eq 'personal' -and
        $info.sha256.PSObject.Properties[$mainDll].Value -ne $env:DOF_EXPECTED_QA_GAME_SHA256) {
        throw "Expected an independently verified personal build of $mainDll"
    }
    $item = Get-Item -LiteralPath (Join-Path $Folder 'Deal or Force Launcher.exe')
    $game = Get-Item -LiteralPath (Join-Path $Folder 'Deal or Force.exe')
    if (!$item.VersionInfo.ProductVersion -or $item.VersionInfo.ProductVersion -ne $game.VersionInfo.ProductVersion) {
        throw "The launcher version does not match the game."
    }
    if (Test-Path -LiteralPath (Join-Path $Folder 'TestProfile')) { throw 'Do not ship a used test profile.' }
    Assert-LauncherReleaseNotes $Folder
}

function Assert-LauncherArchive {
    param([Parameter(Mandatory=$true)][string]$Archive, [Parameter(Mandatory=$true)][string]$Source)
    $sourceRoot = [IO.Path]::GetFullPath($Source).TrimEnd('\','/')
    Assert-LauncherFolder $sourceRoot
    $leaf = [IO.Path]::GetFileName($sourceRoot)
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
    $id = 'dof-launcher-' + [Guid]::NewGuid().ToString('N')
    $test = Join-Path $temp $id
    New-Item -ItemType Directory -Path $test -ErrorAction Stop | Out-Null
    $complete = $false
    try {
        # The existing ZIP container gate has already checked names and collisions.
        [IO.Compression.ZipFile]::ExtractToDirectory($Archive, $test)
        $folder = Join-Path $test $leaf
        foreach ($name in @('BUILD_INFO.json','Deal or Force.exe','Deal or Force Launcher.exe','Deal or Force.pck')) {
            if ((Get-FileHash -LiteralPath (Join-Path $folder $name)).Hash -ne
                (Get-FileHash -LiteralPath (Join-Path $sourceRoot $name)).Hash) { throw "ZIP mismatch: $name" }
        }
        Assert-LauncherFolder $folder
        $meta = Get-Content -LiteralPath (Join-Path $folder 'BUILD_INFO.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $exe = Join-Path $folder 'Deal or Force Launcher.exe'
        # Exercise the real WPF button in a fresh unpacking, without interactive desktop input.
        $prev = $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR
        $bindings = $env:DOF_CONTENT_SELECTION
        $trap = Join-Path $test 'decoy'
        New-Item -ItemType Directory -Path $trap | Out-Null
        $sentinel = Join-Path $trap 'content_selection.json'
        [IO.File]::WriteAllText($sentinel,'{"enabledMods":[]}')
        $before = (Get-FileHash -LiteralPath $sentinel).Hash
        try {
            $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = Join-Path $test 'bundle'
            $env:DOF_CONTENT_SELECTION = $sentinel
            # A pre-gate launcher understands --profile and --snapshot. If substituted,
            # it must exit without opening a normal profile or starting gameplay.
            $sandboxProfile = Join-Path $folder 'TestProfile\Documents\Bayte Realization\Deal or Force'
            $legacyProbe = Join-Path $test 'unexpected-snapshot.png'
            $arguments = '--verify-launcher --profile "' + $sandboxProfile + '" --snapshot "' + $legacyProbe + '"'
            $process = Start-Process -FilePath $exe -WorkingDirectory $folder -ArgumentList $arguments -WindowStyle Hidden -PassThru
        } finally {
            $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR = $prev
            $env:DOF_CONTENT_SELECTION = $bindings
        }
        $null = $process.Handle
        if (!$process.WaitForExit(900000)) {
            if ($PSVersionTable.PSVersion.Major -ge 7) { $process.Kill($true) }
            else { $process.Kill() }
            throw "Launcher exceeded verification deadline. Inspect $test"
        }
        if (Test-Path -LiteralPath $legacyProbe) { throw 'Launcher does not support verified game startup.' }
        if ($process.ExitCode -ne 0) { throw "Launcher failed with exit $($process.ExitCode) in $test" }
        $profile = Join-Path $folder 'TestProfile\Documents\Bayte Realization\Deal or Force'
        $selection = Join-Path $profile 'content_selection.json'
        $report = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $profile 'logs\launcher.log')
        $engine = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $folder 'TestProfile\launch-check.log')
        if (!(Test-Path -LiteralPath $selection -PathType Leaf) -or
            (Get-FileHash -LiteralPath $sentinel).Hash -ne $before -or
            !$report.Contains(('Started ' + (Join-Path $folder 'Deal or Force.exe'))) -or
            !$report.Contains(('profile ' + $selection)) -or !$report.Contains('Game exited: 0') -or
            !$engine.Contains(('[folders] root=' + $profile + ' ')) -or !$engine.Contains('moved=0 skipped=0') -or
            !$engine.Contains('[mods] Discovery complete') -or $engine -match '(?m)^(?:SCRIPT |SHADER )?ERROR:') {
            throw "The game or profile did not pass launcher verification in $test"
        }
        if ($meta.profile_mode -eq 'personal') {
            if ($report.Contains('--verify-build') -or (Get-ChildItem -LiteralPath (Join-Path $profile 'saves') -File -Recurse -Force)) {
                throw 'Expected an empty personal game profile with no imported saves.'
            }
        } elseif (!$engine.Contains('EXPORT_VERIFY failures=0')) {
            throw 'The packaged release did not pass its in-game export probe.'
        }
        Write-Host "PASS launcher clean ZIP game + launcher $($process.Id)"
        Write-Host (($report -split '\r?\n' | Where-Object { $_ -match 'Started |Game exited:' }) -join [Environment]::NewLine)
        Write-Host (($engine -split '\r?\n' | Where-Object { $_ -match '^\[folders\]|^EXPORT_VERIFY failures=' }) -join [Environment]::NewLine)
        $complete = $true
    } finally {
        if ($complete) {
            $real = (Resolve-Path -LiteralPath $test).ProviderPath
            if ($real -ne $test -or [IO.Path]::GetDirectoryName($real) -ne $temp -or
                [IO.Path]::GetFileName($real) -ne $id -or (Get-Item -LiteralPath $real).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw 'Temporary launcher folder changed.'
            }
            if (Get-ChildItem -LiteralPath $real -Recurse -Force -Attributes ReparsePoint | Select-Object -First 1) {
                throw 'A link appeared in the temporary launcher folder.'
            }
            Remove-Item -LiteralPath $real -Recurse -Force
        } else { Write-Warning "Launcher check preserved its isolated folder at $test" }
    }
}

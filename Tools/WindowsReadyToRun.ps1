# Loaded by build.ps1 only for -WindowsReadyToRun. No tools are discovered or installed.
# The compiler is a trusted executable explicitly supplied by the builder.

function Assert-DofR2RPath([string]$Path) {
    if ($Path -notmatch '^[A-Za-z]:[\\/]' -or $Path.Substring(2) -match '[:*?\[\]]') {
        throw "ReadyToRun requires a fully qualified local path without wildcards: $Path"
    }
    for ($p = [IO.Path]::GetFullPath($Path); $p; $p = [IO.Path]::GetDirectoryName($p)) {
        if (Test-Path -LiteralPath $p) {
            $entry = Get-Item -LiteralPath $p -Force -ErrorAction Stop
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "ReadyToRun refuses a linked path: $p"
            }
        }
    }
}

function Get-DofR2RVersion([string]$File) {
    $product = [Diagnostics.FileVersionInfo]::GetVersionInfo($File).ProductVersion
    $match = [regex]::Match($product, '^(\d+\.\d+\.\d+)(?:-(?:servicing|rtm)\.[0-9.]+)?(?:\+[0-9A-Za-z.]+)?$')
    if (-not $match.Success) { throw "Cannot establish a release version for $File ($product)." }
    return [version]$match.Groups[1].Value
}

function New-DofR2RPlan([string]$ProjectRoot, [string]$ExportRoot, [string]$Compiler) {
    if ($PSVersionTable.PSVersion.Major -lt 7 -or !$IsWindows -or
        [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture -ne 'X64') {
        throw 'Use x64 PowerShell 7+ on Windows for ReadyToRun and its PE metadata checks.'
    }
    Assert-DofR2RPath $Compiler
    $tool = Get-Item -LiteralPath $Compiler -Force -ErrorAction Stop
    if ($tool.PSIsContainer -or $tool.Name -ine 'crossgen2.exe' -or
        $tool.VersionInfo.OriginalFilename -notin @('crossgen2.dll', 'crossgen2.exe')) {
        throw 'Supply the full path to a local Microsoft crossgen2.exe.'
    }
    $version = Get-DofR2RVersion $tool.FullName
    $framework = ([xml](Get-Content -LiteralPath (Join-Path $ProjectRoot 'DealOrForce.csproj') -Raw)).SelectSingleNode('/Project/PropertyGroup/TargetFramework').InnerText
    if ("net$($version.Major).$($version.Minor)" -ne $framework) {
        throw "crossgen2 $version does not match the project target $framework."
    }

    $build = [IO.Path]::GetFullPath((Join-Path $ProjectRoot 'build'))
    $outPath = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($ExportRoot))
    Assert-DofR2RPath $outPath
    if (!$outPath.StartsWith($build + '\', [StringComparison]::OrdinalIgnoreCase) -or
        (Test-Path -LiteralPath $outPath)) {
        throw "ReadyToRun requires a new output directory below $build."
    }
    for ($p = [IO.Path]::GetDirectoryName($outPath); $p -and $p -ine $ProjectRoot; $p = [IO.Path]::GetDirectoryName($p)) {
        if ((Test-Path -LiteralPath (Join-Path $p 'BUILD_INFO.json')) -or
            (Test-Path -LiteralPath (Join-Path $p 'Deal or Force.exe'))) {
            throw "Cannot nest a new build inside an existing export: $p"
        }
    }
    $expected = ([xml](Get-Content -LiteralPath (Join-Path $ProjectRoot 'GameVersion.props') -Raw)).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
    [pscustomobject]@{
        Compiler = $tool.FullName
        CompilerHash = (Get-FileHash -LiteralPath $tool.FullName -Algorithm SHA256).Hash
        Version = $version
        GameVersion = [version]$expected
        BuildRoot = $build
        ExportRoot = $outPath
        Assembly = Join-Path $outPath 'data_DealOrForce_windows_x86_64\DealOrForce.dll'
    }
}

function Get-DofR2RImage([string]$File, [bool]$Compiled) {
    Assert-DofR2RPath $File
    $name = [Reflection.AssemblyName]::GetAssemblyName($File)
    if ($name.Name -cne 'DealOrForce') { throw "Unexpected assembly: $($name.FullName)" }
    $pe = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($File))
    try {
        $headers = $pe.PEHeaders
        $native = $headers.CorHeader.ManagedNativeHeaderDirectory
        $meta = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        if (!$Compiled) {
            if ($native.Size -ne 0 -or !($headers.CorHeader.Flags -band [Reflection.PortableExecutable.CorFlags]::ILOnly)) {
                throw 'Expected a plain IL game assembly from the new export.'
            }
        } else {
            if ($headers.CoffHeader.Machine -ne 'Amd64' -or $native.Size -lt 16 -or $native.RelativeVirtualAddress -le 0) {
                throw 'The compiler did not produce an x64 managed native image.'
            }
            # dotnet/runtime src/coreclr/inc/readytorun.h. Check the actual CLR directory,
            # including nonempty RuntimeFunctions (102) and MethodDefEntryPoints (103).
            $section = $pe.GetSectionData($native.RelativeVirtualAddress)
            [byte[]]$data = $section.GetContent(0, $native.Size)
            $count = [BitConverter]::ToUInt32($data,12)
            if ([BitConverter]::ToUInt32($data,0) -ne 0x00525452 -or 16L + 12L * $count -gt $native.Size) {
                throw 'Malformed ReadyToRun header.'
            }
            $found = @()
            for ($i = 16; $i -lt 16 + 12 * $count; $i += 12) {
                $kind = [BitConverter]::ToUInt32($data,$i)
                if ($kind -notin @(102,103)) { continue }
                $rva = [BitConverter]::ToInt32($data,$i + 4)
                $size = [BitConverter]::ToInt32($data,$i + 8)
                if ($rva -le 0 -or $size -le 0 -or $pe.GetSectionData($rva).Length -lt $size) {
                    throw "Invalid ReadyToRun code section $kind."
                }
                $found += $kind
            }
            if (102 -notin $found -or 103 -notin $found) { throw 'ReadyToRun code sections are missing.' }
        }
        [pscustomobject]@{
            Name = $name.FullName
            Version = $name.Version
            Module = $meta.GetGuid($meta.GetModuleDefinition().Mvid)
            Methods = $meta.MethodDefinitions.Count
            Hash = (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash
        }
    } finally { $pe.Dispose() }
}

function Get-DofR2RRuntime([string]$Directory, [version]$CompilerVersion) {
    $core = Join-Path $Directory 'System.Private.CoreLib.dll'
    $config = Join-Path $Directory 'DealOrForce.runtimeconfig.json'
    $deps = Join-Path $Directory 'DealOrForce.deps.json'
    foreach ($path in @($core, $config, $deps)) { Assert-DofR2RPath $path }
    $options = (Get-Content -LiteralPath $config -Raw | ConvertFrom-Json).runtimeOptions
    $frameworks = @($options.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App')
    $runtime = Get-DofR2RVersion $core
    $line = $runtime.ToString(2)
    if ($frameworks.Count -ne 1 -or $frameworks[0].version -ne $runtime.ToString() -or
        $options.tfm -ne "net$line" -or $CompilerVersion.ToString(2) -ne $line -or $CompilerVersion -gt $runtime) {
        throw "Incompatible crossgen2 ($CompilerVersion), runtimeconfig or CoreLib ($runtime)."
    }
    $target = (Get-Content -LiteralPath $deps -Raw | ConvertFrom-Json -AsHashtable).runtimeTarget.name
    if ($target -ne ".NETCoreApp,Version=v$line/win-x64") { throw "Unexpected runtime target: $target" }
    if ($CompilerVersion -ne $runtime) {
        Write-Warning "Using an earlier servicing compiler ($CompilerVersion) with runtime $runtime. Runtime verification is required."
    }
    return $runtime
}

function Invoke-DofWindowsR2R($Plan, [string]$Assembly) {
    if ($Assembly -ine $Plan.Assembly -or (Test-Path -LiteralPath (Join-Path $Plan.ExportRoot 'BUILD_INFO.json'))) {
        throw 'Only the game DLL inside this newly exported Windows x64 build can be precompiled.'
    }
    $directory = [IO.Path]::GetDirectoryName($Assembly)
    $original = Get-DofR2RImage $Assembly $false
    if ($original.Version -ne $Plan.GameVersion) { throw "Unexpected game version $($original.Version)." }
    $runtime = Get-DofR2RRuntime $directory $Plan.Version
    if ((Get-FileHash -LiteralPath $Plan.Compiler -Algorithm SHA256).Hash -ne $Plan.CompilerHash) {
        throw 'The supplied crossgen2 executable changed during the export.'
    }

    # Keep compiler output and backup outside the player folder, on the same volume.
    $scratch = Join-Path $Plan.BuildRoot ('.r2r-' + [Guid]::NewGuid().ToString('N'))
    $image = Join-Path $scratch 'DealOrForce.dll'
    $backup = Join-Path $scratch 'original.il'
    New-Item -Path $scratch -ItemType Directory -ErrorAction Stop | Out-Null
    try {
        # Only managed references from this runtime. Relative names keep the native
        # command line short even when the checkout is under a deep directory.
        $arguments = [Collections.Generic.List[string]]::new()
        foreach ($file in Get-ChildItem -LiteralPath $directory -File -Filter '*.dll' | Sort-Object Name) {
            if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked DLL: $($file.Name)" }
            try { [void][Reflection.AssemblyName]::GetAssemblyName($file.FullName) }
            catch [BadImageFormatException] { continue }
            $arguments.Add('-r')
            $arguments.Add('.\' + $file.Name)
        }
        Write-Host "== Windows ReadyToRun: crossgen2 $($Plan.Version), runtime $runtime, DealOrForce.dll =="
        Push-Location -LiteralPath $directory -ErrorAction Stop
        try {
            & $Plan.Compiler $Assembly -o $image @arguments --targetos windows --targetarch x64 -O --parallelism 3
            if ($LASTEXITCODE -ne 0) { throw "crossgen2 failed with exit code $LASTEXITCODE." }
        } finally { Pop-Location }

        $ready = Get-DofR2RImage $image $true
        if ($ready.Name -cne $original.Name -or $ready.Module -ne $original.Module -or
            $ready.Methods -ne $original.Methods -or $ready.Hash -eq $original.Hash) {
            throw 'The ReadyToRun result does not match the input assembly identity, MVID or method count.'
        }
        Assert-DofR2RPath $Assembly
        if ((Get-FileHash -LiteralPath $Assembly -Algorithm SHA256).Hash -ne $original.Hash) {
            throw 'The exported assembly changed while crossgen2 was running.'
        }
        [IO.File]::Replace($image, $Assembly, $backup)
        if ((Get-FileHash -LiteralPath $Assembly -Algorithm SHA256).Hash -ne $ready.Hash) {
            [IO.File]::Replace($backup, $Assembly, $image)
            throw 'ReadyToRun hash mismatch. Restored the original assembly.'
        }
        Write-Host "  ReadyToRun SHA256=$($ready.Hash) IL=$($original.Hash) compiler=$($Plan.CompilerHash)"
        [IO.File]::Delete($backup)
    } finally {
        # Never recursively remove a compiler-created tree. Retain recovery data on failure.
        if (Test-Path -LiteralPath $backup) { Write-Warning "Original assembly retained at $backup" }
        else {
            if (Test-Path -LiteralPath $image) { Remove-Item -LiteralPath $image -Force }
            if (!(Get-ChildItem -LiteralPath $scratch -Force)) { [IO.Directory]::Delete($scratch) }
        }
    }
}

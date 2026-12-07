# What Tools\build.ps1 -Platform linux needs beyond the Windows build: the native kernels as a
# Linux library, a check that the package holds a Linux game and nothing native from Windows,
# the build manifest both platforms write, and a .tar.gz that keeps the executable bit.
#
# The export itself runs on Windows (Godot exports a Linux build from any host). What cannot
# run here is the result: there is no Linux on this machine, so nothing in this file loads the
# library or starts the game. They read file headers instead.


# The ELF header fields a loader would refuse on: 64-bit, little-endian, x86-64, and the kind of
# file (2 = executable, 3 = shared object or position-independent executable).
function Get-ElfHeader([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $bytes = New-Object byte[] 64
        if ($stream.Read($bytes, 0, 64) -lt 64) { return $null }
        if ($bytes[0] -ne 0x7F -or $bytes[1] -ne 0x45 -or $bytes[2] -ne 0x4C -or $bytes[3] -ne 0x46) { return $null }
        [pscustomobject]@{
            Is64 = $bytes[4] -eq 2
            LittleEndian = $bytes[5] -eq 1
            Type = [BitConverter]::ToUInt16($bytes, 16)
            Machine = [BitConverter]::ToUInt16($bytes, 18)
        }
    }
    finally { $stream.Dispose() }
}

function Test-LinuxExecutable([string]$Path) {
    $elf = Get-ElfHeader $Path
    if (-not $elf) { throw "$Path is not an ELF file: Godot did not export a Linux binary." }
    if (-not $elf.Is64 -or -not $elf.LittleEndian -or $elf.Machine -ne 0x3E -or $elf.Type -notin @(2, 3)) {
        throw ("$Path is not a 64-bit x86-64 Linux executable (class64={0}, LE={1}, machine=0x{2:X}, type={3})." -f $elf.Is64, $elf.LittleEndian, $elf.Machine, $elf.Type)
    }
    Write-Host ("  Linux executable: ELF64 x86-64, {0:N1} MB" -f ((Get-Item -LiteralPath $Path).Length / 1MB)) -ForegroundColor Green
}

# The library cannot be loaded here, so it is read: an ELF64 x86-64 shared object whose symbol
# table names the three entry points the loader binds first. Problems is empty when it is fit.
function Test-LinuxNativeKernel([string]$Path) {
    $problems = @()
    $elf = Get-ElfHeader $Path
    if (-not $elf) { $problems += 'it is not an ELF file' }
    elseif (-not $elf.Is64 -or $elf.Machine -ne 0x3E -or $elf.Type -ne 3) {
        $problems += ('it is not an x86-64 shared object (class64={0}, machine=0x{1:X}, type={2})' -f $elf.Is64, $elf.Machine, $elf.Type)
    }
    $text = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($Path))
    foreach ($symbol in 'dof_kernels_abi_version', 'dof_kernels_simd_level', 'dof_kernels_capabilities') {
        if (-not $text.Contains($symbol)) { $problems += "it does not export $symbol" }
    }
    [pscustomobject]@{ Path = $Path; Problems = $problems; Built = (Get-Item -LiteralPath $Path).LastWriteTime }
}

# libdof_kernels.so from tmp_logs\native_kernels\linux-x64, where Tools/build-native-kernels.sh
# (run inside Linux, WSL included) leaves it. Windows has no Linux linker, so this never builds
# it: without one the Linux build ships with every kernel in C#, and says so. A library that is
# there but unfit or older than its Rust sources stops the build unless -AllowMissing.
function Resolve-LinuxNativeKernel([string]$ProjectRoot, [switch]$AllowMissing) {
    Write-Host '== native SIMD kernels (libdof_kernels.so) ==' -ForegroundColor Cyan
    $staged = Join-Path $ProjectRoot 'tmp_logs\native_kernels\linux-x64\libdof_kernels.so'
    if (-not (Test-Path -LiteralPath $staged -PathType Leaf)) {
        Write-Warning ("No Linux build of native\dof_kernels in this tree ($staged). The Linux package ships WITHOUT " +
            'libdof_kernels.so: every native kernel (diplomacy, market, distances, map raster bakes, the wartime graph, ' +
            'economy and combat) runs as C#, as the game says in its log ([dof-kernels] available=False). Build the ' +
            'library inside Linux with Tools/build-native-kernels.sh (docs/LINUX.md) and run this build again.')
        return $null
    }
    $kernel = Test-LinuxNativeKernel $staged
    $crate = Join-Path $ProjectRoot 'native\dof_kernels'
    $inputs = @(Get-ChildItem -LiteralPath (Join-Path $crate 'src') -Recurse -File)
    foreach ($name in @('Cargo.toml', 'Cargo.lock', 'build.rs')) {
        $file = Join-Path $crate $name
        if (Test-Path -LiteralPath $file -PathType Leaf) { $inputs += Get-Item -LiteralPath $file }
    }
    $newest = $inputs | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if ((Get-Item -LiteralPath $staged).LastWriteTimeUtc -lt $newest.LastWriteTimeUtc) {
        $kernel.Problems += "$($newest.Name) ($($newest.LastWriteTime.ToString('yyyy-MM-dd HH:mm'))) is newer than the library ($($kernel.Built.ToString('yyyy-MM-dd HH:mm'))); build it again with Tools/build-native-kernels.sh"
    }
    if ($kernel.Problems.Count -eq 0) {
        Write-Host ("  libdof_kernels.so: ELF64 x86-64 shared object, built {0:yyyy-MM-dd HH:mm}, {1:N0} KB" -f $kernel.Built, ((Get-Item -LiteralPath $staged).Length / 1KB)) -ForegroundColor Green
        return $kernel
    }
    $explanation = "The Linux libdof_kernels.so in this tree is unfit: $($kernel.Problems -join '; ')."
    if (-not $AllowMissing) { throw ($explanation + ' To ship the Linux build without it on purpose, pass -ShipWithoutNativeKernels.') }
    Write-Warning ($explanation + ' Continuing without it because -ShipWithoutNativeKernels was passed: every kernel runs as C#.')
    return $null
}

# A managed assembly is a PE file with a CLI header (data directory 14). A Linux package may carry
# hundreds of those and must carry no native Windows image: coreclr.dll, clrjit.dll, hostfxr.dll,
# dof_kernels.dll, any .exe. Returns the names of every native Windows image under $Folder.
function Get-NativeWindowsImages([string]$Folder) {
    $native = @()
    foreach ($file in Get-ChildItem -LiteralPath $Folder -Recurse -File -Include '*.dll', '*.exe') {
        $stream = [IO.File]::OpenRead($file.FullName)
        $reader = New-Object IO.BinaryReader($stream)
        try {
            if ($stream.Length -lt 0x40 -or $reader.ReadUInt16() -ne 0x5A4D) { continue }
            $stream.Position = 0x3C; $pe = $reader.ReadInt32()
            if ($pe -le 0 -or $pe + 24 -gt $stream.Length) { continue }
            $stream.Position = $pe
            if ($reader.ReadUInt32() -ne 0x4550) { continue }
            $stream.Position = $pe + 24
            $directories = if ($reader.ReadUInt16() -eq 0x20B) { $pe + 24 + 112 } else { $pe + 24 + 96 }
            $stream.Position = $directories + 14 * 8
            $cliRva = $reader.ReadUInt32()
            if ($cliRva -eq 0 -or $file.Extension -eq '.exe') { $native += $file.FullName.Substring($Folder.Length).TrimStart('\') }
        }
        finally { $reader.Dispose() }
    }
    return $native
}

# What a Linux package must and must not hold, beyond what both platforms check.
function Test-LinuxPackage([string]$OutputDirectory, [string]$DataDirectory) {
    $problems = @()
    foreach ($runtime in 'libcoreclr.so', 'libhostfxr.so', 'libhostpolicy.so', 'libclrjit.so', 'libSystem.Native.so', 'System.Private.CoreLib.dll') {
        if (-not (Test-Path -LiteralPath (Join-Path $DataDirectory $runtime) -PathType Leaf)) { $problems += "the .NET runtime for linux-x64 lacks $runtime" }
    }
    $windows = @(Get-NativeWindowsImages $OutputDirectory)
    if ($windows.Count -gt 0) { $problems += "native Windows images: $(($windows | Select-Object -First 8) -join ', ')" }
    foreach ($sharedObject in Get-ChildItem -LiteralPath $DataDirectory -File -Filter '*.so') {
        $elf = Get-ElfHeader $sharedObject.FullName
        if (-not $elf -or $elf.Machine -ne 0x3E) { $problems += "$($sharedObject.Name) is not an x86-64 ELF library" }
    }
    return $problems
}

# "4.8.rc2.mono.official.0123abcd" -> "Godot 4.8 RC 2 (.NET 10)", the way BUILD_INFO.json writes it.
function Format-EngineName([string]$EngineVersion, [string]$ProjectFile) {
    $parts = $EngineVersion.Split('.')
    $status = if ($parts.Count -gt 2) { $parts[2] } else { '' }
    $label = switch -Regex ($status) {
        '^rc(\d+)$' { " RC $($Matches[1])"; break }
        '^beta(\d+)$' { " Beta $($Matches[1])"; break }
        '^dev(\d+)$' { " Dev $($Matches[1])"; break }
        default { '' }
    }
    $framework = ([xml](Get-Content -LiteralPath $ProjectFile -Raw)).Project.PropertyGroup.TargetFramework | Where-Object { $_ } | Select-Object -First 1
    $dotnet = if ($framework -match '^net(\d+)') { " (.NET $($Matches[1]))" } else { '' }
    return "Godot $($parts[0]).$($parts[1])$label$dotnet"
}

# BUILD_INFO.json beside the executable: which release, which commit, which engine, and the
# SHA-256 of the files a player would be asked to check. The launcher reads it on Windows
# (Tools/Launcher/LauncherTools.cs, BuildManifest); on Linux it is for the person helping.
function Write-BuildInfo {
    param(
        [Parameter(Mandatory = $true)][string]$OutputDirectory,
        [Parameter(Mandatory = $true)][string]$ProjectRoot,
        [Parameter(Mandatory = $true)][string]$Release,
        [Parameter(Mandatory = $true)][string]$Engine,
        [Parameter(Mandatory = $true)][string]$Platform,
        [Parameter(Mandatory = $true)][string[]]$Files,
        [string]$NativeKernels = ''
    )
    $commit = ''
    try { $commit = (& git -C $ProjectRoot rev-parse --short=8 HEAD 2>$null | Select-Object -First 1) } catch { $commit = '' }
    if (-not $commit) { $commit = 'unknown' }
    $hashes = [ordered]@{}
    foreach ($relative in $Files) {
        $full = Join-Path $OutputDirectory $relative
        if (Test-Path -LiteralPath $full -PathType Leaf) {
            $hashes[$relative.Replace('\', '/')] = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    }
    $manifest = [ordered]@{
        release = $Release
        build_id = $commit.Trim()
        date = (Get-Date -Format 'yyyy-MM-dd')
        engine = $Engine
        platform = $Platform
    }
    if ($NativeKernels) { $manifest['native_kernels'] = $NativeKernels }
    $manifest['sha256'] = $hashes
    $path = Join-Path $OutputDirectory 'BUILD_INFO.json'
    [IO.File]::WriteAllText($path, ($manifest | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding($false)))
    Write-Host "  BUILD_INFO.json: $Release, $($commit.Trim()), $($hashes.Count) file hashes" -ForegroundColor Green
}

# A .tar.gz whose single top folder is the game folder, with Unix modes a Linux player can run:
# directories 0755, files 0644, the game binary and shared libraries 0755. Windows' own tar.exe
# records every file as 0666 and every folder as 0777 and cannot be told otherwise, so the
# archive is written here: ustar headers, a PAX record for a path longer than ustar allows.
function Write-TarGz {
    param(
        [Parameter(Mandatory = $true)][string]$SourceFolder,
        [Parameter(Mandatory = $true)][string]$Archive,
        [string[]]$Executables = @()
    )
    $folder = [IO.Path]::GetFullPath($SourceFolder).TrimEnd('\', '/')
    $top = [IO.Path]::GetFileName($folder)
    $utf8 = New-Object Text.UTF8Encoding($false)
    $zero = New-Object byte[] 512

    function Set-Field([byte[]]$Header, [int]$Offset, [int]$Length, [string]$Text) {
        $bytes = [Text.Encoding]::ASCII.GetBytes($Text)
        [Array]::Copy($bytes, 0, $Header, $Offset, [Math]::Min($bytes.Length, $Length))
    }
    function New-Header([byte[]]$NameBytes, [string]$Prefix, [int]$Mode, [long]$Size, [long]$Time, [char]$Type) {
        $header = New-Object byte[] 512
        [Array]::Copy($NameBytes, 0, $header, 0, $NameBytes.Length)
        Set-Field $header 100 8 ([Convert]::ToString($Mode, 8).PadLeft(7, '0'))
        Set-Field $header 108 8 '0000000'
        Set-Field $header 116 8 '0000000'
        Set-Field $header 124 12 ([Convert]::ToString($Size, 8).PadLeft(11, '0'))
        Set-Field $header 136 12 ([Convert]::ToString($Time, 8).PadLeft(11, '0'))
        Set-Field $header 148 8 '        '
        $header[156] = [byte]$Type
        Set-Field $header 257 6 'ustar'
        Set-Field $header 263 2 '00'
        if ($Prefix) { $prefixBytes = $utf8.GetBytes($Prefix); [Array]::Copy($prefixBytes, 0, $header, 345, $prefixBytes.Length) }
        $sum = 0; foreach ($b in $header) { $sum += $b }
        Set-Field $header 148 8 (([Convert]::ToString($sum, 8).PadLeft(6, '0')) + [char]0 + ' ')
        return $header
    }
    function Write-Entry($Gzip, [string]$Name, [int]$Mode, [long]$Size, [long]$Time, [char]$Type) {
        $nameBytes = $utf8.GetBytes($Name)
        $prefix = ''
        if ($nameBytes.Length -gt 100) {
            # ustar: a prefix of up to 155 bytes and a name of up to 100, split at a slash.
            $split = -1
            for ($i = $Name.Length - 1; $i -gt 0; $i--) {
                if ($Name[$i] -ne '/') { continue }
                if ($utf8.GetByteCount($Name.Substring(0, $i)) -le 155 -and $utf8.GetByteCount($Name.Substring($i + 1)) -le 100) { $split = $i; break }
            }
            if ($split -gt 0) { $prefix = $Name.Substring(0, $split); $nameBytes = $utf8.GetBytes($Name.Substring($split + 1)) }
            else {
                $record = " path=$Name`n"
                $length = $utf8.GetByteCount($record)
                $total = $length + $length.ToString().Length
                if ($total.ToString().Length -ne $length.ToString().Length) { $total++ }
                $paxBytes = $utf8.GetBytes("$total$record")
                $paxHeader = New-Header ($utf8.GetBytes('PaxHeader')) '' 420 $paxBytes.Length $Time 'x'
                $Gzip.Write($paxHeader, 0, 512)
                $Gzip.Write($paxBytes, 0, $paxBytes.Length)
                $pad = (512 - ($paxBytes.Length % 512)) % 512
                if ($pad -gt 0) { $Gzip.Write($zero, 0, $pad) }
                # The ustar name is a stand-in; readers take the PAX path above.
                $nameBytes = $utf8.GetBytes($Name.Substring(0, [Math]::Min($Name.Length, 99)))
                if ($nameBytes.Length -gt 100) { $nameBytes = [byte[]]($nameBytes[0..99]) }
            }
        }
        $header = New-Header $nameBytes $prefix $Mode $Size $Time $Type
        $Gzip.Write($header, 0, 512)
    }

    $epoch = New-Object DateTime 1970, 1, 1, 0, 0, 0, ([DateTimeKind]::Utc)
    $file = [IO.File]::Open($Archive, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        $gzip = New-Object IO.Compression.GZipStream($file, [IO.Compression.CompressionLevel]::Optimal)
        try {
            $now = [long][Math]::Floor(([DateTime]::UtcNow - $epoch).TotalSeconds)
            Write-Entry $gzip "$top/" 493 0 $now '5'
            [string[]]$directories = [IO.Directory]::GetDirectories($folder, '*', [IO.SearchOption]::AllDirectories)
            [Array]::Sort($directories, [StringComparer]::Ordinal)
            foreach ($directory in $directories) {
                $relative = $directory.Substring($folder.Length).TrimStart('\').Replace('\', '/')
                $stamp = [long][Math]::Floor(([IO.Directory]::GetLastWriteTimeUtc($directory) - $epoch).TotalSeconds)
                Write-Entry $gzip "$top/$relative/" 493 0 $stamp '5'
            }
            [string[]]$files = [IO.Directory]::GetFiles($folder, '*', [IO.SearchOption]::AllDirectories)
            [Array]::Sort($files, [StringComparer]::Ordinal)
            foreach ($path in $files) {
                $relative = $path.Substring($folder.Length).TrimStart('\').Replace('\', '/')
                $info = New-Object IO.FileInfo($path)
                $executable = ($Executables -contains $relative) -or $relative.EndsWith('.so', [StringComparison]::Ordinal)
                $mode = if ($executable) { 493 } else { 420 }
                $time = [long][Math]::Floor(($info.LastWriteTimeUtc - $epoch).TotalSeconds)
                Write-Entry $gzip "$top/$relative" $mode $info.Length $time '0'
                $source = $info.OpenRead()
                try { $source.CopyTo($gzip, 1MB) } finally { $source.Dispose() }
                $pad = (512 - ($info.Length % 512)) % 512
                if ($pad -gt 0) { $gzip.Write($zero, 0, $pad) }
            }
            $gzip.Write($zero, 0, 512)
            $gzip.Write($zero, 0, 512)
        }
        finally { $gzip.Dispose() }
    }
    finally { $file.Dispose() }
}

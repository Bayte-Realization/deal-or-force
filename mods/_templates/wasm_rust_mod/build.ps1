[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $Destination
)

# Build outside the source template. A rebuild replaces the module only, so the
# author's manifest, translations and other files in the package stay intact.
$ErrorActionPreference = 'Stop'
$output = [System.IO.Path]::GetFullPath($Destination)
$id = 'rainy_day_reserve'
$manifest = Join-Path $output 'manifest.json'
if (Test-Path -LiteralPath $manifest) {
    $package = Get-Content -LiteralPath $manifest -Encoding UTF8 -Raw | ConvertFrom-Json
    if ($package.id -ne $id -or $package.wasm -ne "corecode/$id.wasm") {
        throw 'The destination belongs to another mod. Choose a new output directory.'
    }
}

$base = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath())
$leaf = 'dof-rust-source-' + [Guid]::NewGuid().ToString('N')
$scratch = Join-Path $base $leaf
[void][System.IO.Directory]::CreateDirectory((Join-Path $scratch 'src'))
try {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Cargo.toml') -Destination $scratch
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'src/lib.rs') -Destination (Join-Path $scratch 'src')
    $target = Join-Path $scratch 'target'
    Push-Location -LiteralPath $scratch
    try {
        & cargo build --offline --release --target wasm32-unknown-unknown --target-dir $target
        if ($LASTEXITCODE -ne 0) { throw "Cargo failed with exit code $LASTEXITCODE." }
    }
    finally { Pop-Location }

    $binary = Join-Path $target "wasm32-unknown-unknown/release/$id.wasm"
    $code = Join-Path $output 'corecode'
    [void][System.IO.Directory]::CreateDirectory($code)
    Copy-Item -LiteralPath $binary -Destination $code -Force
    if (!(Test-Path -LiteralPath $manifest)) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'manifest.json') -Destination $manifest
    }
    Write-Output $output
}
finally {
    $dir = Get-Item -LiteralPath $scratch
    if ($dir.FullName -eq [System.IO.Path]::GetFullPath((Join-Path $base $leaf)) -and
        $dir.Name -eq $leaf -and !($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $dir.FullName -Force -Recurse
    }
}

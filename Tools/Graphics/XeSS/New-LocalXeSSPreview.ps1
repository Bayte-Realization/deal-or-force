# Local test only. The output depends on the verified Windows export, and must not be archived as a release.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$BaseExport,
    [Parameter(Mandatory)][string]$MonoTemplate,
    [Parameter(Mandatory)][string]$IntelRuntime,
    [Parameter(Mandatory)][string]$IntelLicense,
    [Parameter(Mandatory)][string]$Destination
)
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $BaseExport).Path
$out=[IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $out) { throw 'The preview requires a new folder.' }
if ($out.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Keep test components outside the export.' }
$manifest=Get-Content -LiteralPath (Join-Path $root 'BUILD_INFO.json') -Raw | ConvertFrom-Json
if ($manifest.platform -ne 'windows-x86_64') { throw 'A verified Windows x64 export is required.' }
$data='data_DealOrForce_windows_x86_64'
foreach ($name in 'Deal or Force Launcher.exe','Deal or Force.pck',"$data/DealOrForce.dll") {
    $expected=$manifest.sha256.$name
    if (!$expected -or (Get-FileHash -LiteralPath (Join-Path $root $name)).Hash -ne $expected) {
        throw "Windows export integrity check failed for $name"
    }
}
foreach ($name in $data,'game','mods') {
    if (!(Test-Path -LiteralPath (Join-Path $root $name) -PathType Container)) { throw "Missing $name" }
}
# This helper is specific to the tested Intel 3.0.2 x64 release. Never load a look-alike DLL.
if ((Get-FileHash -LiteralPath $IntelRuntime).Hash -ne '251659DD84A3E84DE67C886A4186E01F3ECA49B00641906FE38BB6B807E5D5B7' -or
    (Get-FileHash -LiteralPath $IntelLicense).Hash -ne '784BE42C39A4A4D03CF85D88E15E59D75828FCA773CE45B8DBFFFBD7EAF208DF') {
    throw 'Check the Intel SDK binary and original license.'
}
$signature=Get-AuthenticodeSignature -LiteralPath $IntelRuntime
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'CN=Intel Corporation') {
    throw 'Intel signature check failed.'
}
if (!(Test-Path -LiteralPath $MonoTemplate -PathType Leaf)) { throw 'Expected a locally built Mono template.' }
New-Item -ItemType Directory -Path $out | Out-Null
Copy-Item -LiteralPath $MonoTemplate -Destination (Join-Path $out 'Deal or Force.exe')
Copy-Item -LiteralPath $IntelRuntime -Destination (Join-Path $out 'libxess.dll')
Copy-Item -LiteralPath $IntelLicense -Destination (Join-Path $out 'LICENSE-Intel-XeSS.txt')
foreach ($name in 'Deal or Force Launcher.exe','Deal or Force.pck','LICENSE','LICENSE-EXCEPTIONS.md','THIRD_PARTY_NOTICES.md','CHANGELOG.md','CHANGELOG.ru.md') {
    $path=Join-Path $root $name
    if (Test-Path -LiteralPath $path) { Copy-Item -LiteralPath $path -Destination $out }
}
foreach ($name in $data,'game','mods') {
    New-Item -ItemType Junction -Path (Join-Path $out $name) -Target (Join-Path $root $name) | Out-Null
}
$manifest.engine='Godot 4.8 .NET · XeSS local test · Vulkan'
$manifest.build_id="$($manifest.build_id)-xess-local"
$manifest.sha256.'Deal or Force.exe'=(Get-FileHash -LiteralPath (Join-Path $out 'Deal or Force.exe')).Hash.ToLowerInvariant()
$manifest.sha256 | Add-Member -NotePropertyName 'libxess.dll' -NotePropertyValue ((Get-FileHash -LiteralPath $IntelRuntime).Hash.ToLowerInvariant())
$manifest | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $out 'BUILD_INFO.json') -Encoding utf8
@"
Local test only. Do not redistribute. Intel XeSS SDK 3.0.2. See LICENSE-Intel-XeSS.txt.
Select Vulkan in the launcher, then a map scale below 100% and Intel XeSS-SR in the video settings.
This preview shares its data, mods and game profile with the original build.
Keep the original folder in place. Its path is $root
"@ | Set-Content -LiteralPath (Join-Path $out 'LOCAL-TEST.txt') -Encoding utf8
Write-Output "LOCAL_XESS=$out"

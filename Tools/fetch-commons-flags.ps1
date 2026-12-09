# Download flags from Wikimedia Commons into game/gfx/flags at the game's flag height (512), and print
# the rows game/gfx/CREDITS.md keeps for them (file, source, licence, author).
#   pwsh Tools/fetch-commons-flags.ps1 -List flags.tsv [-Height 512]
# The list is "<sprite>`t<Commons file title>" per line, e.g. "flag_uni`tFile:Flag of UNITA.svg".
# Commons renders the SVG to PNG itself (imageinfo's thumburl); PIL resamples it to the height.
param(
    [Parameter(Mandatory = $true)][string]$List,
    [int]$Height = 512,
    [string]$Out = "game/gfx/flags"
)
$ErrorActionPreference = 'Stop'
$headers = @{ 'User-Agent' = 'DealOrForceFlagFetch/1.0 (https://github.com/Bayte-Realization/deal-or-force)' }
$scratch = Join-Path ([IO.Path]::GetTempPath()) 'dof-commons-flags'
New-Item -ItemType Directory -Force -Path $scratch | Out-Null

function Plain([string]$html) {
    if (-not $html) { return '' }
    $text = [regex]::Replace($html, '<[^>]+>', '')
    $text = [Net.WebUtility]::HtmlDecode($text) -replace '\s+', ' '
    return $text.Trim()
}

foreach ($line in Get-Content -LiteralPath $List) {
    if (-not $line.Trim() -or $line.StartsWith('#')) { continue }
    $sprite, $title = $line -split "`t", 2
    $url = 'https://commons.wikimedia.org/w/api.php?action=query&format=json&prop=imageinfo&iiprop=url|extmetadata&iiurlwidth=1600&titles=' +
        [uri]::EscapeDataString($title)
    $page = (Invoke-RestMethod -Uri $url -Headers $headers -TimeoutSec 60).query.pages.PSObject.Properties.Value | Select-Object -First 1
    $info = $page.imageinfo | Select-Object -First 1
    if (-not $info) { Write-Warning "$sprite : no file '$title'"; continue }
    $raw = Join-Path $scratch "$sprite.png"
    Invoke-WebRequest -Uri $info.thumburl -Headers $headers -OutFile $raw -TimeoutSec 120
    $target = Join-Path $Out "$sprite.png"
    python -c "from PIL import Image; import sys; i=Image.open(sys.argv[1]).convert('RGB'); w=round(i.width*int(sys.argv[3])/i.height); i.resize((w,int(sys.argv[3])), Image.LANCZOS).save(sys.argv[2], optimize=True); print(w)" $raw $target $Height | Out-Null
    $meta = $info.extmetadata
    $licence = Plain $meta.LicenseShortName.value
    $artist = Plain $meta.Artist.value
    $name = $title -replace '^File:', ''
    "| ``$sprite.png`` | [$name]($($info.descriptionurl)) | $licence | $artist |"
}

# Lays the table of FormableTests --flag-sheet-only out as one picture: every flag of a world with its
# tag, its sprite and its primary culture, for a person to look over in one glance.
#   pwsh Tools/flag-sheet.ps1 -Table tmp_logs/flag-sheet/flag-sheet-1986.tsv [-Out sheet.png] [-Columns 12] [-Filter SOV,CSK] [-Kind country|both|movement]
param(
    [Parameter(Mandatory = $true)][string]$Table,
    [string]$Out = "",
    [int]$Columns = 12,
    [string]$Filter = "",
    [string]$Kind = ""
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$rows = Import-Csv -LiteralPath $Table -Delimiter "`t"
$tags = @($Filter -split ',' | Where-Object { $_ })
if ($tags.Count -gt 0) { $rows = $rows | Where-Object { $tags -contains $_.tag } }
if ($Kind) { $rows = $rows | Where-Object { $_.kind -like $Kind } }
if (-not $Out) { $Out = [IO.Path]::ChangeExtension($Table, '.png') }

$cellW = 150; $cellH = 118; $flagW = 120; $flagH = 80
$count = @($rows).Count
$lines = [Math]::Ceiling($count / $Columns)
$sheet = New-Object System.Drawing.Bitmap ($cellW * $Columns), ([Math]::Max(1, $lines) * $cellH)
$g = [System.Drawing.Graphics]::FromImage($sheet)
$g.Clear([System.Drawing.Color]::FromArgb(40, 40, 44))
$g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
$font = New-Object System.Drawing.Font 'Segoe UI', 9, ([System.Drawing.FontStyle]::Bold)
$small = New-Object System.Drawing.Font 'Segoe UI', 7
$white = [System.Drawing.Brushes]::White
$grey = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(190, 190, 190))
$red = [System.Drawing.Brushes]::OrangeRed

function Load-Picture([string]$path) {
    if (-not $path -or -not (Test-Path -LiteralPath $path)) { return $null }
    if ($path.EndsWith('.rgba')) {
        if ($path -notmatch '_(\d+)x(\d+)\.rgba$') { return $null }
        $w = [int]$Matches[1]; $h = [int]$Matches[2]
        $bytes = [IO.File]::ReadAllBytes($path)
        $bmp = New-Object System.Drawing.Bitmap $w, $h
        for ($y = 0; $y -lt $h; $y++) {
            for ($x = 0; $x -lt $w; $x++) {
                $i = ($y * $w + $x) * 4
                $bmp.SetPixel($x, $y, [System.Drawing.Color]::FromArgb($bytes[$i + 3], $bytes[$i], $bytes[$i + 1], $bytes[$i + 2]))
            }
        }
        return $bmp
    }
    return [System.Drawing.Image]::FromFile((Resolve-Path -LiteralPath $path).Path)
}

$i = 0
foreach ($row in $rows) {
    $cx = ($i % $Columns) * $cellW; $cy = [Math]::Floor($i / $Columns) * $cellH
    $picture = Load-Picture $row.picture
    if ($picture) {
        $g.DrawImage($picture, ($cx + 15), ($cy + 4), $flagW, $flagH)
        $picture.Dispose()
    } else {
        $g.DrawString('NO PICTURE', $font, $red, ($cx + 25), ($cy + 34))
    }
    $label = "$($row.tag)  $($row.culture)"
    if ($row.kind -eq 'movement') { $label += '  (mov)' }
    $g.DrawString($label, $font, $white, ($cx + 4), ($cy + 86))
    $sprite = $row.sprite -replace '^flag_', ''
    if ($sprite.Length -gt 30) { $sprite = $sprite.Substring(0, 30) }
    $g.DrawString($sprite, $small, $grey, ($cx + 4), ($cy + 102))
    $i++
}
$g.Dispose()
$sheet.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$sheet.Dispose()
"sheet: $Out ($count flags)"

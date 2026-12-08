# Banners for the armed movements of game/common/movements/43_conflicts_2024.json and the Gaza faction
# of history/factions/2024, drawn so that none of them borrows the flag of the state it fights. Simple
# marks, not copies of the groups' own banners, most of which are lettering. Run again to redraw:
#   powershell -ExecutionPolicy Bypass -File Tools\generate_conflict_flags_2024.ps1
Add-Type -AssemblyName System.Drawing

$targetDir = Join-Path (Split-Path $PSScriptRoot -Parent) 'game\gfx\flags'
$w = 768
$h = 512

function New-Brush([string]$hex) {
    New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml($hex))
}

function Add-Disc($g, [string]$hex, [double]$x, [double]$y, [double]$size) {
    $d = $size * $h
    $g.FillEllipse((New-Brush $hex), [float]($x * $w - $d / 2), [float]($y * $h - $d / 2), [float]$d, [float]$d)
}

function Add-Ring($g, [string]$hex, [double]$x, [double]$y, [double]$size) {
    $d = $size * $h
    $pen = New-Object System.Drawing.Pen([System.Drawing.ColorTranslator]::FromHtml($hex), [float]($d * 0.12))
    $g.DrawEllipse($pen, [float]($x * $w - $d / 2), [float]($y * $h - $d / 2), [float]$d, [float]$d)
    $pen.Dispose()
}

function Add-Star($g, [string]$hex, [double]$x, [double]$y, [double]$size, [int]$points = 5, [double]$inner = 0.4) {
    $outer = $size * $h / 2
    $list = New-Object System.Drawing.PointF[] ($points * 2)
    for ($i = 0; $i -lt $points * 2; $i++) {
        $angle = -[Math]::PI / 2 + $i * [Math]::PI / $points
        $r = if ($i % 2 -eq 0) { $outer } else { $outer * $inner }
        $list[$i] = New-Object System.Drawing.PointF([float]($x * $w + $r * [Math]::Cos($angle)), [float]($y * $h + $r * [Math]::Sin($angle)))
    }
    $g.FillPolygon((New-Brush $hex), $list)
}

function Save-Flag([string]$tag, [string[]]$stripes, [double[]]$weights, [scriptblock]$emblems) {
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    # The field without smoothing (a smoothed rectangle leaves a pale hairline at the edge), the marks with it.
    if (-not $weights) { $weights = @(1) * $stripes.Count }
    $total = ($weights | Measure-Object -Sum).Sum
    $top = 0.0
    for ($i = 0; $i -lt $stripes.Count; $i++) {
        $height = $h * $weights[$i] / $total
        $g.FillRectangle((New-Brush $stripes[$i]), 0, [int][Math]::Floor($top), $w, [int][Math]::Ceiling($height) + 1)
        $top += $height
    }
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    & $emblems $g
    $bmp.Save((Join-Path $targetDir "flag_$tag.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}

# Hamas's green.
Save-Flag 'gza' @('#1f7a3a') $null { param($g) Add-Ring $g '#f4f4f0' 0.5 0.5 0.40 }

# The Islamic State and its provinces fly one black standard with a white seal.
foreach ($tag in 'isi', 'isk', 'iss', 'ism', 'dis') {
    Save-Flag $tag @('#111111') $null { param($g) Add-Disc $g '#f2f2f2' 0.5 0.56 0.42; Add-Ring $g '#111111' 0.5 0.56 0.28 }
}

# Boko Haram: a black field, a plain white ring.
Save-Flag 'jas' @('#141414') $null { param($g) Add-Ring $g '#efefef' 0.5 0.5 0.38 }

# The FARC's tricolour, which the dissidents kept.
Save-Flag 'emc' @('#fcd116', '#003893', '#ce1126') @(2, 1, 1) { param($g) Add-Star $g '#f5f5f5' 0.5 0.38 0.30 }

# Red, with the party's gold.
Save-Flag 'npa' @('#c8102e') $null { param($g) Add-Star $g '#f2c400' 0.5 0.5 0.46 }

# Patani red, a white star.
Save-Flag 'brv' @('#8b1a1a') $null { param($g) Add-Star $g '#f5f5f5' 0.5 0.5 0.42 }

# Black over Baloch green.
Save-Flag 'jaa' @('#1a1a1a', '#2e7d32') $null { param($g) Add-Disc $g '#f2f2f2' 0.5 0.5 0.22 }

# The militias' yellow and green.
Save-Flag 'kth' @('#e8b80f') $null { param($g) Add-Disc $g '#1f6b2e' 0.5 0.5 0.46 }

# The hills' red, white and black, a gold sun.
Save-Flag 'kno' @('#b0221e', '#f4f1e6', '#1a1a1a') $null { param($g) Add-Star $g '#d4a017' 0.5 0.5 0.28 16 0.7 }

# Blue, white, savanna green, an ochre star.
Save-Flag 'cpc' @('#2b4c7e', '#f4f1e6', '#4c7a2a') $null { param($g) Add-Star $g '#d4a017' 0.5 0.5 0.30 }

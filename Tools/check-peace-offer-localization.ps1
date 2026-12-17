# Requires PowerShell 7.4+ (the same .NET composite format parser as the game).
# pwsh -NoProfile -File Tools/check-peace-offer-localization.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$loc = Join-Path $root 'game/localization'
$sim = Join-Path $root 'Scripts/Simulation/PeaceOffers.cs'
$ui = Join-Path $root 'Scripts/ui/PeaceOfferUI.cs'
$catalog = 'zz_740_peace_offer_localization.json'
$prefix = 'peace_offer.'
$problems = [System.Collections.Generic.List[string]]::new()
$opts = [System.Text.Json.JsonDocumentOptions]::new()
$opts.AllowTrailingCommas = $true
$opts.CommentHandling = [System.Text.Json.JsonCommentHandling]::Skip
$docs = @('.json', '.yaml', '.yml')

function Read-PeaceTable($file, $table) {
    $text = [IO.File]::ReadAllText($file.FullName)
    if (-not $text.Contains($prefix) -and -not $text.Contains('\u')) { return }
    if ($file.Extension -ne '.json') { throw "Scoped audit needs JSON table support for $($file.FullName)" }
    $doc = [System.Text.Json.JsonDocument]::Parse($text, $opts)
    try {
        foreach ($row in $doc.RootElement.EnumerateObject()) {
            if (-not $row.Name.StartsWith($prefix, [StringComparison]::Ordinal)) { continue }
            # Runtime ignores non-string declarations instead of overwriting an earlier value.
            if ($row.Value.ValueKind -ne [System.Text.Json.JsonValueKind]::String) {
                $problems.Add("$($file.FullName): $($row.Name) is not a string")
                continue
            }
            $table[$row.Name] = $row.Value.GetString()
        }
    } finally { $doc.Dispose() }
}

# Strip JSON escapes before checking index, alignment/format and numeric placeholders.
# CompositeFormat rejects malformed braces; set comparison permits reordering/repetition.
function Signature([string]$text) {
    [void][System.Text.CompositeFormat]::Parse($text)
    $slots = [regex]::Matches($text, '(?:\{\{|\}\})|(?<slot>\{[0-9]+(?:\s*,[^{}:]+)?(?:\s*:[^{}]+)?\})')
    return (@($slots | Where-Object { $_.Groups['slot'].Success } |
        ForEach-Object { $_.Groups['slot'].Value -replace '\s','' } | Sort-Object -CaseSensitive -Unique) -join '|')
}

$expected = [System.Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
Read-PeaceTable (Get-Item (Join-Path $loc "english/$catalog")) $expected
if ($expected.Count -lt 17) { throw "Incomplete source manifest: $($expected.Count) < 17" }
$src = (Get-Content $sim -Raw) + (Get-Content $ui -Raw)
$refs = @([regex]::Matches($src, '"(peace_offer\.[a-z0-9_.]+)"') |
    ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
foreach ($key in $refs) {
    if (-not $expected.ContainsKey($key)) { $problems.Add("C# uses undeclared peace offer key $key") }
}
foreach ($key in $expected.Keys) {
    if ($key -cnotin $refs) { $problems.Add("Source does not exercise registered key $key") }
}

# Catch the legacy interpolated English leak without treating localization keys as raw text.
$legacy = '(?:has put a settlement to you|has asked to end the war|\{name\} proposes |proposes a settlement|They will wait|day\(s\)|other offer\(s\)|province\(s\)|more region\(s\)|They also want|They propose an end to the war on the pre-war border|The offer lapsed unanswered|The offer was refused)'
Select-String -LiteralPath $sim,$ui -Pattern $legacy | Where-Object {
    $_.Line -notmatch '^\s*//' -and $_.Line -notmatch '\b(?:Tr|Loc\.(?:Format|Get|Plural))\s*\('
} | ForEach-Object { $problems.Add("$($_.Filename):$($_.LineNumber): legacy raw English offer copy") }

$languages = @(Get-ChildItem -LiteralPath $loc -Directory | Where-Object {
    Test-Path -LiteralPath (Join-Path $_.FullName '_language.json')
} | Sort-Object Name)
if ($languages.Count -lt 12) { throw "Missing base locale descriptors: $($languages.Count) < 12" }
foreach ($language in $languages) {
    $effective = [System.Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $flat = Get-ChildItem -LiteralPath $loc -File | Where-Object {
        $_.BaseName -eq $language.Name -and $_.Extension -in $docs
    }
    $folder = Get-ChildItem -LiteralPath $language.FullName -File | Where-Object {
        $_.BaseName -ne '_language' -and $_.Extension -in $docs
    }
    foreach ($file in @($flat | Sort-Object Name) + @($folder | Sort-Object Name)) {
        Read-PeaceTable $file $effective
    }
    foreach ($key in $expected.Keys) {
        $value = $null
        if (-not $effective.TryGetValue($key, [ref]$value) -or [string]::IsNullOrWhiteSpace($value)) {
            $problems.Add("$($language.Name) / ${key}: missing local text (would fall back)")
            continue
        }
        try {
            if ((Signature $value) -cne (Signature $expected[$key])) {
                $problems.Add("$($language.Name) / ${key}: placeholder or number format differs")
            }
        } catch { $problems.Add("$($language.Name) / ${key}: invalid composite format: $_") }
        if ($language.Name -ne 'english' -and $value -ceq $expected[$key]) {
            $problems.Add("$($language.Name) / ${key}: copies the English source")
        }
    }
}
if ($problems.Count -gt 0) {
    $problems | Write-Output
    throw "$($problems.Count) peace-offer localization problem(s)"
}
"Peace offer: $($expected.Count) locally translated keys x $($languages.Count) base languages"

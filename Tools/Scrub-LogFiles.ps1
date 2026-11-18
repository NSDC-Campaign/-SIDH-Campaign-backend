<#
.SYNOPSIS
  Removes candidate link codes and mobile numbers from existing SIDH API log files.

.DESCRIPTION
  Older builds wrote secrets into the application logs:
    - the candidate form-link code, because the request log recorded the URL path
      (/api/forms/token/<code>), and in message bodies and Ozonetel request bodies;
    - recipients' mobile numbers, in Ozonetel request bodies and simulated SMS lines.
  The current build no longer logs them. This script cleans files written before that.

  It replaces only those values, keeps every other character, and reports counts, never
  the values themselves. DRY RUN by default: it changes nothing unless -Apply is given.
  With -Apply each file is rewritten in place. Run it on a COPY first if unsure.

.PARAMETER Path
  Folder containing MyAppLog-*.txt files (searched non-recursively).

.PARAMETER Apply
  Actually rewrite the files. Without it the script only counts what it would change.

.EXAMPLE
  .\Scrub-LogFiles.ps1 -Path "D:\Projects\SIDH Communication Platform\backend\SIDH_Api\SIDH_Api\Logs"
  .\Scrub-LogFiles.ps1 -Path "C:\Downloads\prod-logs" -Apply
#>
param(
    [Parameter(Mandatory = $true)][string]$Path,
    [switch]$Apply
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath $Path -PathType Container)) { throw "Folder not found: $Path" }

# Applied in this order. The mobile-number rule is last so digits inside a code that an
# earlier rule already removed are not considered again.
$rules = @(
    @{ Name = 'link code in an /api/forms/token/ or /api/track/form-submitted/ path'
       Pattern = '(?<p>/api/(?:forms/token|track/form-submitted)/)(?!\[redacted\])[^\s/?#"]+'
       Evaluator = { param($m) $m.Groups['p'].Value + '[redacted]' } },
    @{ Name = 'link code in a /form/ URL'
       Pattern = '(?<p>/form/)[A-Za-z0-9_-]{20,}'
       Evaluator = { param($m) $m.Groups['p'].Value + '[redacted]' } },
    @{ Name = 'FormLinkCode value'
       Pattern = '(?<p>FormLinkCode:\s*)(?!\[redacted\])[^\s,]+'
       Evaluator = { param($m) $m.Groups['p'].Value + '[redacted]' } },
    @{ Name = 'template "text" value in a request body'
       Pattern = '(?<p>"text"\s*:\s*)"(?!\[redacted\]")(?:[^"\\]|\\.)*"'
       Evaluator = { param($m) $m.Groups['p'].Value + '"[redacted]"' } },
    @{ Name = 'simulated SMS body'
       Pattern = '(?<p>\bBody:\s)(?!\[redacted\]).*'
       Evaluator = { param($m) $m.Groups['p'].Value + '[redacted]' } },
    # 10 to 13 digits that are not part of a longer number and not the 'kookoo_id' prefix
    # after a colon: a mobile number. Keep the last four digits.
    @{ Name = 'mobile number (last 4 digits kept)'
       Pattern = '(?<![\d:])(?<n>\d{6,9})(?<l>\d{4})(?!\d)'
       Evaluator = { param($m) ('*' * $m.Groups['n'].Length) + $m.Groups['l'].Value } }
)

$files = Get-ChildItem -LiteralPath $Path -Filter 'MyAppLog-*.txt' -File
if (-not $files) { Write-Host "No MyAppLog-*.txt files in $Path"; return }

$totals = [ordered]@{}; foreach ($r in $rules) { $totals[$r.Name] = 0 }
$filesChanged = 0

foreach ($file in $files) {
    $original = [System.IO.File]::ReadAllText($file.FullName)
    $text = $original
    foreach ($r in $rules) {
        $totals[$r.Name] += ([regex]::Matches($text, $r.Pattern)).Count
        $text = [regex]::Replace($text, $r.Pattern, [System.Text.RegularExpressions.MatchEvaluator]$r.Evaluator)
    }
    if ($text -ne $original) {
        $filesChanged++
        if ($Apply) { [System.IO.File]::WriteAllText($file.FullName, $text, (New-Object System.Text.UTF8Encoding($false))) }
    }
}

Write-Host ""
Write-Host ("{0} {1} file(s) scanned in {2}" -f $(if ($Apply) { 'APPLIED:' } else { 'DRY RUN:' }), $files.Count, $Path)
foreach ($r in $rules) { Write-Host ("  {0,-70} {1}" -f $r.Name, $totals[$r.Name]) }
Write-Host ("  files {0}: {1}" -f $(if ($Apply) { 'rewritten' } else { 'that would be rewritten' }), $filesChanged)
if (-not $Apply) { Write-Host "Nothing was changed. Re-run with -Apply to clean the files." }

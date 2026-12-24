#requires -Version 5.1
[CmdletBinding()]
param([string] $Assets)
if (!$Assets) { $Assets = Join-Path $PSScriptRoot '..\src\Yorikado\Assets' }

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$groups = @(Get-ChildItem -LiteralPath $Assets -File -Filter '*.json' |
    Where-Object Name -cmatch '^(en|ru)\..+\.json$' |
    ForEach-Object { $_.Name.Substring(3) } | Sort-Object -Unique)
if (!$groups.Count) { throw 'No translation files found.' }

# The WPF client loads all dictionaries for a language into a single lookup.
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($group in $groups) {
    $strings = @{}
    foreach ($lang in 'en','ru') {
        $path = Join-Path $Assets "$lang.$group"
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing $lang.$group" }
        $json = [IO.File]::ReadAllText((Get-Item -LiteralPath $path).FullName) | ConvertFrom-Json
        $entries = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
        foreach ($entry in $json.PSObject.Properties) {
            if ($entry.Value -isnot [string] -or [string]::IsNullOrWhiteSpace($entry.Value)) {
                throw "Empty or non-text translation in $lang.$group for $($entry.Name)"
            }
            $entries.Add($entry.Name, $entry.Value)
        }
        if (!$entries.Count) { throw "Empty dictionary in $lang.$group" }
        $strings[$lang] = $entries
    }
    $difference = Compare-Object @($strings.en.Keys) @($strings.ru.Keys) -CaseSensitive
    if ($difference) { throw "Key mismatch in $group for $($difference.InputObject -join ', ')" }
    foreach ($key in $strings.en.Keys) {
        if (!$seen.Add($key)) { throw "Duplicate translation across files for $key" }
        $formats = foreach ($lang in 'en','ru') {
            $tokens = [regex]::Matches($strings[$lang][$key], '\{\d+[^{}]*\}')
            (@($tokens | ForEach-Object Value | Sort-Object) -join '|')
        }
        if ($formats[0] -cne $formats[1]) { throw "Format placeholder mismatch in $group for $key" }
    }
}
Write-Output "PASS $($seen.Count) matching translation keys in $($groups.Count) English and Russian file pairs"

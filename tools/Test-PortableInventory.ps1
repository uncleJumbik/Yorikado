# Read-only RC audit against the approved 0.6.6 tree. Never start a packaged binary here.
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $Baseline, [Parameter(Mandatory)] [string] $PackageDirectory)
$ErrorActionPreference='Stop'
$before=(Get-Item -LiteralPath $Baseline).FullName
$after=(Get-Item -LiteralPath $PackageDirectory).FullName
$known=@{}
foreach ($item in Get-ChildItem -LiteralPath $before -Force -File -Recurse) {
    $known[$item.FullName.Substring($before.Length+1)]=$item.FullName
}
$extra=@('CONTENTS.sha256','DESK.txt','STATIONS.txt','THIRD-PARTY.txt',
    'licenses\Microsoft.NETCore.App.Runtime.win-x64\LICENSE.TXT',
    'licenses\Microsoft.NETCore.App.Runtime.win-x64\THIRD-PARTY-NOTICES.TXT',
    'licenses\Microsoft.AspNetCore.App.Runtime.win-x64\LICENSE.txt',
    'licenses\Microsoft.AspNetCore.App.Runtime.win-x64\THIRD-PARTY-NOTICES.TXT',
    'licenses\Microsoft.WindowsDesktop.App.Runtime.win-x64\LICENSE')
if (Test-Path -LiteralPath "$after\Yorikado Demo.exe") {
    $extra += @('Yorikado Demo.exe','Client\Yorikado.Demo.dll','Client\Yorikado.Demo.deps.json','Client\Yorikado.Demo.runtimeconfig.json')
}
foreach ($name in $extra) {
    if (!(Test-Path -LiteralPath (Join-Path $after $name) -PathType Leaf)) {throw "Missing $name"}
}
$root=(Get-Item -LiteralPath "$PSScriptRoot\..").FullName
# Rebuilt without the previous absolute debug record, identical in both processes.
if ((Get-FileHash -LiteralPath "$after\Client\Yorikado.Core.dll").Hash -ne
    (Get-FileHash -LiteralPath "$after\Server\Yorikado.Core.dll").Hash) {throw 'Inconsistent shared library'}
$count=0
$unchanged=0
foreach ($item in Get-ChildItem -LiteralPath $after -Recurse -File -Force) {
    $name=$item.FullName.Substring($after.Length+1)
    if ($name -notin $extra -and !$known.ContainsKey($name)) {throw 'File outside release inventory'}
    if ($known.ContainsKey($name)) {
        if ((Get-FileHash -LiteralPath $item.FullName).Hash -eq (Get-FileHash -LiteralPath $known[$name]).Hash) { $unchanged++ }
        elseif ($name -eq 'Server\Yorikado.Server.staticwebassets.endpoints.json') {
            # Recompression changes timestamps and the order of plain and gzip variants.
            $versions = foreach ($path in $known[$name],$item.FullName) {
                $data = [IO.File]::ReadAllText($path) | ConvertFrom-Json
                foreach ($entry in $data.Endpoints) {
                    foreach ($field in $entry.ResponseHeaders) {
                        if ($field.Name -ceq 'Last-Modified') { $field.Value = 'date' }
                    }
                }
                $data.Endpoints = @($data.Endpoints | Sort-Object Route,AssetFile)
                $data | ConvertTo-Json -Compress -Depth 30
            }
            if ($versions[0] -cne $versions[1]) {throw 'Static assets changed'}
            Write-Output 'PASS same web manifest except Last-Modified and endpoint order'
        }
        elseif ($name -notmatch '(^|\\)(Yorikado\.Core\.dll|Yorikado(\.Server)?\.(dll|exe|deps\.json|runtimeconfig\.json)|START\.txt|BACKUP\.txt|REHEARSAL\.txt|APPLICATIONS\.txt)$') {
            throw "Unexpected change from 0.6.6 in $name"
        }
        $known.Remove($name)
    }
    $text=[Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($item.FullName)).Replace([string][char]0,'')
    if ($item.Name -eq 'Yorikado.Core.dll' -and $text.Contains('Yorikado.Core.pdb')) {throw 'Unexpected debug path'}
    foreach ($path in $root,$env:USERPROFILE) {
        foreach ($needle in $path,$path.Replace('\','/'),$path.Replace('\','\\')) {
            if ($text.IndexOf($needle,[StringComparison]::OrdinalIgnoreCase) -ge 0) {throw "Build path in $name"}
        }
    }
    if ($item.Extension -in '.json','.txt','.js','.config','.html' -and
        $text -match '(?i)-----BEGIN (?:[A-Z ]+ )?PRIVATE KEY-----|"(?:passwordHash|accessToken|refreshToken|secret|sessionId|operationId)"\s*:\s*"\S+"|Authorization:\s*Bearer\s+\S+') {
        throw "Unexpected sensitive field in $name"
    }
    $count++
}
$known.Remove('Server\web.config')
if ($known.Count) {throw 'Old kit files missing'}
Write-Output "PASS $count expected files, including $unchanged byte-identical to 0.6.6"
Write-Output 'PASS no unexpected files, developer directory or profile paths, private keys or guest credential field patterns'

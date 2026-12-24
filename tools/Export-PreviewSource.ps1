#requires -Version 5.1
<#
.SYNOPSIS
Create a local source snapshot for review, without using Git or the network.
.EXAMPLE
$release = & .\tools\Export-PreviewSource.ps1
$release | Format-List
Review FILES.sha256 and the extracted files before distributing anything.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

# Only inspect files directly inside named folders. Never walk arbitrary subtrees.
$rules = [ordered]@{
    '.' = 'LICENSE|README(\.ru)?\.md|CONTRIBUTING\.md|SECURITY\.md|CHANGELOG\.md|CODE_OF_CONDUCT\.md|Yorikado\.slnx|\.gitignore|\.gitattributes'
    '.github' = 'pull_request_template\.md|check-locales\.ps1'
    '.github/ISSUE_TEMPLATE' = '[a-z0-9_-]+\.(md|ya?ml)'
    '.github/workflows' = '[a-z0-9_-]+\.ya?ml'
    'docs' = '[a-z0-9_-]+(\.ru)?\.(md|txt|svg|png|gif|jpe?g|webp)'
    'docs/screens' = '[a-z0-9_-]+\.(png|gif|jpe?g|webp)'
    'src/Yorikado' = 'Yorikado\.csproj|[a-z0-9]+\.cs|App\.xaml(\.cs)?|app\.manifest'
    'src/Yorikado/Assets' = 'START\.txt|yorikado\.ico|catalog\.json|(ru|en)\.(login|settings|shell|commerce)\.json'
    'src/Yorikado/Assets/art' = '[a-z0-9_-]+\.png'
    'src/Yorikado/Assets/fonts' = 'OFL\.txt|Manrope-[5-8]00\.ttf'
    'src/Yorikado.Core' = 'Yorikado\.Core\.csproj|[a-z0-9]+\.cs'
    'src/Yorikado.Demo' = 'Yorikado\.Demo\.csproj|Program\.cs'
    'src/Yorikado.Server' = 'Yorikado\.Server\.csproj|[a-z0-9]+\.cs|START\.txt'
    'src/Yorikado.Server/wwwroot' = '[a-z0-9_-]+\.(js|css|html)'
    'tests/Yorikado.LaunchStub' = 'Yorikado\.LaunchStub\.csproj|Program\.cs'
    'tests/Yorikado.Server.Tests' = 'Yorikado\.Server\.Tests\.csproj|[a-z0-9]+\.cs'
    'tests/Yorikado.Tests' = 'Yorikado\.Tests\.csproj|[a-z0-9]+\.cs'
    'tools' = '[a-z0-9_-]+\.(ps1|cjs)'
}

function Get-PlainDirectory([string] $Folder) {
    $path = $root
    foreach ($segment in $Folder.Split('/')) {
        $path = Join-Path $path $segment
        $dir = Get-Item -LiteralPath $path -Force
        if (!$dir.PSIsContainer -or ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Expected a normal directory: $Folder"
        }
    }
    return $dir.FullName
}

$files = @{}
foreach ($folder in $rules.Keys) {
    $directory = Get-PlainDirectory $folder
    foreach ($file in Get-ChildItem -LiteralPath $directory -File -Force) {
        if ($file.Name -notmatch ('^(' + $rules[$folder] + ')$')) { continue }
        if ($file.Name -match '^NOVA|(^|[-_.])(private|local|secrets?|credentials?|profiles|reports?|overrides|backup-data)([-_.]|$)') { continue }
        $relative = if ($folder -eq '.') { $file.Name } else { "$folder/$($file.Name)" }
        if (($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $files.ContainsKey($relative)) {
            throw "Duplicate or linked source file: $relative"
        }
        if ($file.Length -gt 50MB) { throw "Review oversized file: $relative" }
        if ($file.Extension -notmatch '^\.(png|gif|jpe?g|webp|ttf|ico)$') {
            $text = [IO.File]::ReadAllText($file.FullName)
            foreach ($path in $root,$env:USERPROFILE) {
                if (!$path) { continue }
                foreach ($needle in $path,$path.Replace('\','/'),$path.Replace('\','\\')) {
                    if ($text.IndexOf($needle,[StringComparison]::OrdinalIgnoreCase) -ge 0) { throw "Local path in $relative" }
                }
            }
            if ($text -match '-----BEGIN (?:[A-Z ]+ )?PRIVATE KEY-----|"(?:passwordHash|accessToken|refreshToken|secret)"\s*:\s*"[^\s"]+"|Authorization:\s*Bearer\s+[A-Za-z0-9_.-]{16,}') {
                throw "Review potential credentials in $relative"
            }
        }
        $files.Add($relative,$file.FullName)
    }
}
foreach ($required in 'LICENSE','README.md','README.ru.md','Yorikado.slnx','src/Yorikado/Assets/fonts/OFL.txt',
    'src/Yorikado.Server/Yorikado.Server.csproj','src/Yorikado.Demo/Program.cs','tools/Export-PreviewSource.ps1') {
    if (!$files.ContainsKey($required)) { throw "Missing $required" }
}
$project = [xml][IO.File]::ReadAllText($files['src/Yorikado.Server/Yorikado.Server.csproj'])
$version = $project.Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+(-[a-z0-9]+(\.[a-z0-9]+)*)?$') { throw 'Unexpected version' }
$name = "Yorikado-$version-source"

if (!(Test-Path -LiteralPath (Join-Path $root 'artifacts'))) {
    [void](New-Item -ItemType Directory -Path (Join-Path $root 'artifacts'))
}
$artifacts = Get-PlainDirectory 'artifacts'
$work = (New-Item -ItemType Directory -Path (Join-Path $artifacts ('source-' + [guid]::NewGuid().ToString('N').Substring(0,12)))).FullName
$zip = Join-Path $work "$name.zip"
$directory = Join-Path $work $name
$manifest = Join-Path $work 'FILES.sha256'
$checksum = Join-Path $work 'SHA256SUMS.txt'

# Stabilize path order and timestamps. Keep both checksum lists outside the source tree.
[string[]]$paths = $files.Keys
[Array]::Sort($paths, [StringComparer]::Ordinal)
$out = [IO.Compression.ZipFile]::Open($zip,[IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($path in $paths) {
        $entry = $out.CreateEntry("$name/$path")
        $entry.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
        $source = [IO.File]::OpenRead($files[$path])
        try {
            $stream = $entry.Open()
            try { $source.CopyTo($stream) } finally { $stream.Dispose() }
        } finally { $source.Dispose() }
    }
}
finally { $out.Dispose() }

[IO.Compression.ZipFile]::ExtractToDirectory($zip,$work)
$found = @(Get-ChildItem -LiteralPath $directory -File -Force -Recurse)
if ($found.Count -ne $files.Count) { throw 'Unexpected extracted file count' }
$paths | ForEach-Object {
    $hash = (Get-FileHash -LiteralPath (Join-Path $directory $_) -Algorithm SHA256).Hash
    if ($hash -ne (Get-FileHash -LiteralPath $files[$_] -Algorithm SHA256).Hash) { throw "Content mismatch: $_" }
    "$hash  $_"
} | Set-Content -LiteralPath $manifest -Encoding ASCII
$digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
"$digest  $name.zip" | Set-Content -LiteralPath $checksum -Encoding ASCII
[pscustomobject]@{
    WorkDirectory = $work
    Directory = $directory
    Archive = $zip
    Manifest = $manifest
    Checksum = $checksum
    FileCount = $files.Count
    SHA256 = $digest
}

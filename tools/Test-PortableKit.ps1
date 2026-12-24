#requires -Version 5.1
# Run only against your own trusted build. The archive is self-contained.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Archive,
    [Parameter(Mandatory)] [string] $Checksum,
    [Parameter(Mandatory)] [string] $OutputDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA' -or ![Environment]::UserInteractive) {
    throw 'Use an interactive Windows PowerShell -STA session.'
}
$node = (Get-Command node.exe -CommandType Application | Select-Object -First 1).Source
$zip = Get-Item -LiteralPath $Archive
if ($zip.Name -notmatch '^Yorikado-[0-9]+\.[0-9]+\.[0-9]+(?:-(?:rc|preview)\.[0-9]+)?-win-x64\.zip$') { throw 'Unexpected archive name' }
$hash = (Get-FileHash -LiteralPath $zip.FullName).Hash
if (!(([IO.File]::ReadAllLines((Resolve-Path -LiteralPath $Checksum))) -contains "$hash  $($zip.Name)")) { throw 'Archive checksum mismatch' }
$dest = [IO.Path]::GetFullPath($OutputDirectory)
[void][IO.Directory]::CreateDirectory($dest)
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$source = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')).TrimEnd('\') + '\'
$leaf = [regex]::Unescape('Yorikado \u041f\u0440\u043e\u0431\u0430 ') + [guid]::NewGuid().ToString('N').Substring(0,12)
$work = Join-Path $temp $leaf
if ($work.StartsWith($source, [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $work)) {
    throw 'Expected an unused TEMP directory outside the source tree.'
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$package = Join-Path $work $zip.BaseName
# Restrict all entries to the declared root before extraction. No overwrite or in-place updates.
$bundle = [IO.Compression.ZipFile]::OpenRead($zip.FullName)
try {
    foreach ($entry in $bundle.Entries) {
        $path = $entry.FullName.Replace('/','\')
        if (!$path.StartsWith($zip.BaseName + '\') -or $path -match '(^|\\)\.\.?(\\|$)|:') { throw 'Unexpected ZIP entry' }
    }
} finally { $bundle.Dispose() }
[IO.Compression.ZipFile]::ExtractToDirectory($zip.FullName, $work)
Write-Output "PASS extracted $($zip.Name) SHA256 $hash"
Write-Output "External folder suffix: $($leaf.Substring($leaf.Length - 12))"
# Save the full local path only in the tester's private output, outside the distributable archive.
[IO.File]::WriteAllText((Join-Path $dest 'local-folder.txt'), $package)
function Confirm-PortableContents {
    $manifest = Join-Path $package 'CONTENTS.sha256'
    $entries = [IO.File]::ReadAllLines($manifest)
    $found = @(Get-ChildItem -LiteralPath $package -Recurse -File -Force)
    if ($entries.Count + 1 -ne $found.Count) { throw 'Unexpected file count' }
    $seen = @{}
    foreach ($line in $entries) {
        if ($line -notmatch '^([a-f0-9]{64})  (Yorikado Demo\.exe|[a-z0-9._/-]+)$') { throw 'Invalid checksum entry' }
        $relative = $Matches[2]
        $expected = $Matches[1]
        if ($relative.StartsWith('/') -or $relative.Contains('..') -or $seen.ContainsKey($relative)) { throw 'Invalid path' }
        $seen[$relative] = $true
        if ((Get-FileHash -LiteralPath (Join-Path $package $relative)).Hash -ne $expected) { throw "File mismatch $relative" }
    }
    Write-Output "PASS $($entries.Count) file hashes and exact file count in TEMP"
}
Confirm-PortableContents
$manifestHash = (Get-FileHash -LiteralPath "$package\CONTENTS.sha256").Hash
# Restrict only this test process and its children. The installed SDK and machine environment stay intact.
$clean = @{}
foreach ($item in Get-ChildItem Env:) {
    if ($item.Name -match '^(DOTNET_|ASPNETCORE_|COREHOST_|NUGET_|MSBUILD|PATH$)') {
        $clean[$item.Name] = $item.Value
    }
}
Push-Location -LiteralPath $package
try {
    foreach ($key in $clean.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    $env:PATH = "$env:SystemRoot\System32;$env:SystemRoot;$env:SystemRoot\System32\WindowsPowerShell\v1.0"
    if (Get-Command dotnet.exe -ErrorAction SilentlyContinue) { throw 'SDK still on test PATH' }
    Write-Output 'PASS dotnet.exe unavailable on test PATH, DOTNET_* removed for this test only'
    if ($zip.BaseName -like '*-preview.*' -and !(Test-Path -LiteralPath "$package\Yorikado Demo.exe")) {
        throw 'Missing one-click entry point'
    }
    & "$PSScriptRoot\Test-PortableDemo.ps1" -PackageDirectory $package -OutputDirectory $dest
    & $node "$PSScriptRoot\Test-PortablePair.cjs" $package
    if ($LASTEXITCODE) {throw 'Portable WPF station tests failed'}
    if ((Get-FileHash -LiteralPath "$package\CONTENTS.sha256").Hash -ne $manifestHash) {throw 'Changed manifest'}
    Confirm-PortableContents
    if (Get-Process -Name 'Yorikado','Yorikado Demo','Yorikado.Server' -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($package + '\', [StringComparison]::OrdinalIgnoreCase) }) {
        throw 'A test process has not exited'
    }
    Write-Output 'PASS package unchanged after use, no client or server from this directory left running'
}
finally {
    Pop-Location
    foreach ($key in $clean.Keys) { [Environment]::SetEnvironmentVariable($key,$clean[$key],'Process') }
}

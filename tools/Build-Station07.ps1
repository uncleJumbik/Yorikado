#requires -Version 5.1
[CmdletBinding()]
param([string] $DotNet = 'dotnet')

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $project = 'src\Yorikado.Server'
    $version = ([xml](Get-Content "$project\Yorikado.Server.csproj" -Raw)).Project.PropertyGroup.Version
    $name = "Yorikado-Server-$version-win-x64"
    $work = Join-Path $PWD ('artifacts\server-check-' + [guid]::NewGuid().ToString('N'))
    $build = Join-Path $work $name
    $zip = "$build.zip"
    $extract = Join-Path $work 'unpacked'
    Write-Output "Work directory: $work"

    & $DotNet build Yorikado.slnx -c Release --nologo
    if ($LASTEXITCODE) { throw 'Build failed.' }
    foreach ($test in 'Yorikado.Tests','Yorikado.Server.Tests') {
        & $DotNet run --no-build --project "tests\$test" -c Release
        if ($LASTEXITCODE) { throw "$test failed." }
    }
    & $DotNet publish $project -c Release -r win-x64 --self-contained true -p:PublishTrimmed=false -p:DebugType=None -o $build
    if ($LASTEXITCODE) { throw 'Self-contained build failed.' }
    Copy-Item -LiteralPath 'LICENSE','docs\BACKUP.txt',"$project\START.txt" -Destination $build
    [IO.Compression.ZipFile]::CreateFromDirectory($build, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $extract)
    $package = Join-Path $extract $name
    foreach ($item in 'Yorikado.Server.exe','Yorikado.Server.dll','coreclr.dll','LICENSE','START.txt','BACKUP.txt',
                      'wwwroot\shifts.js','wwwroot\pricing.js','wwwroot\login.html','wwwroot\login.js','wwwroot\auth.js',
                      'wwwroot\desk.html','wwwroot\station.html','wwwroot\style.css','wwwroot\client.js',
                      'wwwroot\mark.svg','wwwroot\fonts\OFL.txt','wwwroot\fonts\Manrope-800.ttf') {
        if (!(Test-Path -LiteralPath (Join-Path $package $item) -PathType Leaf)) { throw "Missing $item" }
    }
    if (Get-ChildItem -LiteralPath $package -Recurse -File -Force | Where-Object { $_.Name -match '^(.*\.ybak.*|manifest\.json|(station-[0-9]{2}|stations|operator|tariff|shifts)\.json)' }) {
        throw 'Package contains operator or station data.'
    }
    $pe = [IO.File]::ReadAllBytes((Join-Path $package 'Yorikado.Server.exe'))
    if ([BitConverter]::ToUInt16($pe, [BitConverter]::ToInt32($pe, 60) + 4) -ne 0x8664) { throw 'Expected x64.' }
    & "$PSScriptRoot\Test-Station07.ps1" -PackageDirectory $package
    & "$PSScriptRoot\Test-BackupOffline.ps1" -ServerExe "$package\Yorikado.Server.exe"
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    "$hash  $name.zip" | Set-Content -LiteralPath "$work\SHA256SUMS.txt" -Encoding ASCII
    Write-Output "Verified Windows x64 package: $zip"
    Write-Output "SHA256 $hash"
}
finally {
    Pop-Location
}

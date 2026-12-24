#requires -Version 5.1
[CmdletBinding()]
param([string] $DotNet = 'dotnet', [switch] $Interactive, [string] $PreviousServer, [string] $PairedServer, [string] $PricingServer, [string] $ShiftServer, [string] $RecoveryServer)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '..')
try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $version = ([xml](Get-Content 'src\Yorikado.Server\Yorikado.Server.csproj' -Raw)).Project.PropertyGroup.Version
    $name = "Yorikado-$version-win-x64"
    $work = Join-Path $PWD ('artifacts\station-wpf-' + [guid]::NewGuid().ToString('N'))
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
    foreach ($part in 'Client','Server') {
        $project = if ($part -eq 'Client') { 'src\Yorikado' } else { 'src\Yorikado.Server' }
        & $DotNet publish $project -c Release -r win-x64 --self-contained true -p:PublishTrimmed=false --artifacts-path "$work\compiled" -p:DebugType=None -p:DebugSymbols=false -p:IsTransformWebConfigDisabled=true -o "$build\$part"
        if ($LASTEXITCODE) { throw "Publish failed for $part." }
        Copy-Item -LiteralPath 'LICENSE' -Destination "$build\$part"
    }
    & $DotNet publish src\Yorikado.Demo -c Release -r win-x64 --self-contained true --artifacts-path "$work\compiled" -p:DebugType=None -p:DebugSymbols=false -o "$work\demo"
    if ($LASTEXITCODE) {throw 'Failed to build demo entry point'}
    Copy-Item -LiteralPath "$work\demo\Yorikado Demo.exe" -Destination $build
    foreach ($suffix in 'dll','runtimeconfig.json','deps.json') {
        Copy-Item -LiteralPath "$work\demo\Yorikado.Demo.$suffix" -Destination "$build\Client"
    }
    Copy-Item -LiteralPath 'LICENSE' -Destination $build
    foreach ($guide in 'START','DESK','BACKUP','REHEARSAL','APPLICATIONS','THIRD-PARTY') {
        Copy-Item -LiteralPath "docs\$guide.txt" -Destination $build
    }
    Copy-Item -LiteralPath 'docs\START-Station07.txt' -Destination "$build\STATIONS.txt"
    Copy-Item -LiteralPath 'src\Yorikado\Assets\START.txt' -Destination "$build\Client"
    # Resolve each notice against the version actually shipped in the bundle.
    $runtimes = @{}
    foreach ($config in Get-ChildItem "$build\*\*.runtimeconfig.json" -File) {
        foreach ($framework in (Get-Content $config.FullName -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks) {
            $id = $framework.name + '.Runtime.win-x64'
            if ($runtimes.ContainsKey($id) -and $runtimes[$id] -ne $framework.version) {throw 'Mixed runtime versions'}
            $runtimes[$id] = $framework.version
        }
    }
    if ($runtimes.Count -ne 3) {throw 'Review runtime dependencies and notices'}
    $noticePath = Join-Path $build 'THIRD-PARTY.txt'
    $runtimeVersion = $runtimes['Microsoft.NETCore.App.Runtime.win-x64']
    $notice = [IO.File]::ReadAllText($noticePath) -replace '(?m)^\.NET \d+\.\d+\.\d+',".NET $runtimeVersion"
    [IO.File]::WriteAllText($noticePath, $notice)
    $sources = (Get-Content 'src\Yorikado\obj\project.assets.json' -Raw | ConvertFrom-Json).packageFolders
    foreach ($id in 'Microsoft.NETCore.App.Runtime.win-x64','Microsoft.WindowsDesktop.App.Runtime.win-x64','Microsoft.AspNetCore.App.Runtime.win-x64') {
        if ($runtimes[$id] -ne $runtimeVersion) {throw "Review version of $id"}
        $dirs = @($sources.PSObject.Properties.Name | ForEach-Object {Join-Path $_ "$id\$runtimeVersion"} | Where-Object { Test-Path -LiteralPath $_ })
        if (!$dirs.Count) {throw "Review runtime version and license for $id"}
        $to = New-Item -ItemType Directory -Path "$build\licenses\$id" -Force
        $files = switch ($id) {
            'Microsoft.WindowsDesktop.App.Runtime.win-x64' { 'LICENSE' }
            'Microsoft.NETCore.App.Runtime.win-x64' { 'LICENSE.TXT'; 'THIRD-PARTY-NOTICES.TXT' }
            default { 'LICENSE.txt'; 'THIRD-PARTY-NOTICES.TXT' }
        }
        foreach ($file in $files) { Copy-Item -LiteralPath (Join-Path $dirs[0] $file) -Destination $to.FullName }
    }
    $entries = Get-ChildItem -LiteralPath $build -Recurse -File -Force | Sort-Object FullName
    $entries | ForEach-Object {
        $file = $_.FullName.Substring($build.Length + 1).Replace('\','/')
        "$((Get-FileHash -LiteralPath $_.FullName).Hash)  $file"
    } | Set-Content -LiteralPath "$build\CONTENTS.sha256" -Encoding ASCII
    [IO.Compression.ZipFile]::CreateFromDirectory($build, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
    [IO.Compression.ZipFile]::ExtractToDirectory($zip, $extract)
    $package = Join-Path $extract $name
    foreach ($item in 'LICENSE','START.txt','DESK.txt','STATIONS.txt','THIRD-PARTY.txt','CONTENTS.sha256','BACKUP.txt','REHEARSAL.txt','APPLICATIONS.txt','Client\Assets\fonts\OFL.txt','Client\Assets\catalog.json',
                      'Server\wwwroot\shifts.js','Server\wwwroot\pricing.js','Server\wwwroot\login.html','Server\wwwroot\auth.js','Server\wwwroot\login.js',
                      'Server\wwwroot\fonts\OFL.txt','Server\wwwroot\desk.html','Client\coreclr.dll','Server\coreclr.dll') {
        if (!(Test-Path -LiteralPath (Join-Path $package $item) -PathType Leaf)) { throw "Missing $item" }
    }
    foreach ($item in 'Yorikado Demo.exe','Client\Yorikado.exe','Server\Yorikado.Server.exe') {
        $pe = [IO.File]::ReadAllBytes((Join-Path $package $item))
        if ([BitConverter]::ToUInt16($pe, [BitConverter]::ToInt32($pe, 60) + 4) -ne 0x8664) { throw "Expected x64 for $item." }
    }
    $unexpected = Get-ChildItem -LiteralPath $package -Recurse -Force | Where-Object {
        $_.Name -match '^(.*\.ybak.*|manifest\.json|(operator|tariff|shifts)\.json.*|stations?(-[0-9]{2})?\.json.*|profiles|overrides|private|(?:.*\.)?launchers\.json|Yorikado\.LaunchStub.*|.*\.(log|key|pfx))$'
    }
    if ($unexpected) { throw 'Package contains unexpected local data.' }
    Write-Output 'PASS Windows x64 entry points, assets, no overrides, operator or station data'
    foreach ($lang in 'ru-RU','en-US') {
        $app = Start-Process -FilePath "$package\Client\Yorikado.exe" -ArgumentList "--demo --smoke-test --locale $lang" -WorkingDirectory $work -WindowStyle Hidden -Wait -PassThru
        if ($app.ExitCode -ne 0) { throw "WPF smoke test failed for $lang" }
        Write-Output "PASS WPF smoke $lang"
    }
    foreach ($flags in '--quick-start','--station 07 --quick-start','--demo --quick-start --station 07','--station 08','--station 09','--station 00','--station 11','--station 100','--station 07 --station-profile missing.json',
                        '--station-profile missing.json','--station 07 --port 65536','--station=07','--port 5077') {
        $app = Start-Process -FilePath "$package\Client\Yorikado.exe" -ArgumentList $flags -WorkingDirectory $work -WindowStyle Hidden -PassThru
        [void]$app.Handle
        if (!$app.WaitForExit(10000)) { $app.Kill(); throw "Client did not reject invalid flags." }
        if ($app.ExitCode -ne 2) { throw "Expected exit 2 for invalid flags." }
    }
    $hostCheck = Start-Process -FilePath "$package\Yorikado Demo.exe" -ArgumentList '--station 07' -WorkingDirectory $work -PassThru -WindowStyle Hidden
    if (!$hostCheck.WaitForExit(10000) -or $hostCheck.ExitCode -ne 2) {throw 'Demo host accepted external arguments'}
    Write-Output 'PASS invalid station, quick-start and port flags rejected. Demo host rejected extra arguments'
    & "$PSScriptRoot\Test-Station07.ps1" -PackageDirectory "$package\Server"
    if ($PreviousServer) {
        node "$PSScriptRoot\Test-StationMigration.cjs" $PreviousServer "$package\Server\Yorikado.Server.exe"
        if ($LASTEXITCODE) { throw 'Upgrade from 0.6.0 failed.' }
    } else {
        Write-Output 'SKIP migration from 0.6.0 (pass -PreviousServer with the old EXE to include it)'
    }
    if ($PairedServer) {
        node "$PSScriptRoot\Test-StationPricing.cjs" $PairedServer "$package\Server\Yorikado.Server.exe"
        if ($LASTEXITCODE) { throw 'Pricing upgrade from 0.6.1 failed.' }
    } else {
        Write-Output 'SKIP pricing upgrade from 0.6.1 (pass -PairedServer with the old EXE to include it)'
    }
    if ($PricingServer) {
        node "$PSScriptRoot\Test-StationShifts.cjs" $PricingServer "$package\Server\Yorikado.Server.exe"
        if ($LASTEXITCODE) { throw 'Shift upgrade from 0.6.2 failed.' }
    } else {
        Write-Output 'SKIP shift upgrade from 0.6.2 (pass -PricingServer with the old EXE to include it)'
    }
    & "$PSScriptRoot\Test-BackupOffline.ps1" -ServerExe "$package\Server\Yorikado.Server.exe"
    if ($ShiftServer) {
        node "$PSScriptRoot\Test-StationBackup.cjs" $ShiftServer "$package\Server\Yorikado.Server.exe"
        if ($LASTEXITCODE) { throw 'Backup from 0.6.3 failed.' }
    } else {
        Write-Output 'SKIP backup from 0.6.3 (pass -ShiftServer with the old EXE to include it)'
    }
    if ($RecoveryServer) {
        node "$PSScriptRoot\Test-StationRoster.cjs" $RecoveryServer "$package\Server\Yorikado.Server.exe"
        if ($LASTEXITCODE) { throw 'Roster and 0.6.4 backup checks failed.' }
    } else {
        Write-Output 'SKIP legacy 0.6.4 archive and roster (use -RecoveryServer for full checks)'
    }
    if ($Interactive) {
        $stub = 'tests\Yorikado.LaunchStub\bin\Release\net10.0-windows\Yorikado.LaunchStub.exe'
        & "$PSScriptRoot\Test-DemoEntry.ps1" -PackageDirectory "$package\Client" -StubPath $stub -CheckStationFlags
        node "$PSScriptRoot\Test-StationLaunch.cjs" $package $stub
        if ($LASTEXITCODE) { throw 'Station catalog test failed.' }
        node "$PSScriptRoot\Test-StationBrowser.cjs" "$package\Server\Yorikado.Server.exe"
        if ($LASTEXITCODE) { throw 'Browser regression failed.' }
        node "$PSScriptRoot\Test-StationWpf.cjs" $package
        if ($LASTEXITCODE) { throw 'Browser to Windows client test failed.' }
        node "$PSScriptRoot\Test-TwoStations.cjs" $package
        if ($LASTEXITCODE) { throw 'Two-station test failed.' }
        node "$PSScriptRoot\Test-FiveStations.cjs" $package
        if ($LASTEXITCODE) { throw 'Five-station rehearsal failed.' }
    }
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    "$hash  $name.zip" | Set-Content -LiteralPath "$work\SHA256SUMS.txt" -Encoding ASCII
    Write-Output "Windows x64 package: $zip"
    Write-Output "SHA256 $hash"
}
finally {
    Pop-Location
}

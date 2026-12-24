#requires -Version 5.1
# Exercise only offline commands, with a new single-station fixture on each run.
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $ServerExe)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
. "$PSScriptRoot\Start-TestProcess.ps1"

$exe = Get-Item -LiteralPath $ServerExe
if ($exe.PSIsContainer -or $exe.Name -ne 'Yorikado.Server.exe') { throw 'Expected Yorikado.Server.exe.' }

function Invoke-YorikadoOffline([string] $Step, [string[]] $CommandLine, [switch] $Refuse) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $exe.FullName
    $info.WorkingDirectory = $root
    $info.Arguments = ($CommandLine | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $child = Start-YorikadoTestProcess $info
    try {
        $stdout = $child.StandardOutput.ReadToEndAsync()
        $stderr = $child.StandardError.ReadToEndAsync()
        $secret = $null
        if ($CommandLine[0] -eq '--setup-operator') {
            $secret = [guid]::NewGuid().ToString('N')
            $child.StandardInput.WriteLine($secret)
            $child.StandardInput.WriteLine($secret)
        }
        $child.StandardInput.Close()
        if (!$child.WaitForExit(30000)) { throw "$Step timed out." }
        $output = $stdout.Result + $stderr.Result
        if ($output.Contains('YORIKADO_URL=') -or ($secret -and $output.Contains($secret))) {
            throw "$Step produced unexpected output."
        }
        if (($child.ExitCode -ne 0) -ne $Refuse.IsPresent) { throw "$Step returned unexpected exit code $($child.ExitCode)." }
    }
    finally {
        if (!$child.HasExited) { $child.Kill(); [void]$child.WaitForExit(10000) }
        $child.Dispose()
    }
}

function Set-YorikadoEntry([IO.Compression.ZipArchive] $Archive, [string] $Name, [string] $Text) {
    $old = $Archive.GetEntry($Name)
    if ($old) { $old.Delete() }
    $writer = [IO.StreamWriter]::new($Archive.CreateEntry($Name).Open(), [Text.UTF8Encoding]::new($false))
    try { $writer.Write($Text) }
    finally { $writer.Dispose() }
}

function Get-YorikadoDigest([string] $Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Remove-YorikadoFixture([string] $Folder, [string[]] $KnownFiles) {
    if (![IO.Directory]::Exists($Folder) -or ([IO.File]::GetAttributes($Folder) -band [IO.FileAttributes]::ReparsePoint)) {
        return
    }
    foreach ($name in $KnownFiles) { [IO.File]::Delete((Join-Path $Folder $name)) }
    if ([IO.Directory]::GetFileSystemEntries($Folder).Length -eq 0) { [IO.Directory]::Delete($Folder, $false) }
}

$temp = Join-Path ([IO.Path]::GetTempPath()) ('Yorikado offline ' + [guid]::NewGuid().ToString('N'))
$root = (New-Item -ItemType Directory -Path $temp).FullName
$source = Join-Path $root 'single station'
$target = Join-Path $root 'restored data'
$absent = Join-Path $root 'failed restore'
$empty = Join-Path $root 'empty destination'
$backup = Join-Path $root 'single.ybak'
$conflict = Join-Path $root 'conflict.ybak'
$cases = 'corrupt', 'unsupported', 'missing', 'extra'
$station = 'station-07.json'
$fixtureFiles = $station, 'operator.json', 'ignored.txt'
try {
    [void][IO.Directory]::CreateDirectory($source)
    Invoke-YorikadoOffline 'Operator setup' @('--setup-operator', '--data-dir', $source)
    $state = '{"Schema": 2,"Revision":0,"Current":null,"Receipts":{},"Events":[],"StationId":"07","Calculations":[]}'
    [IO.File]::WriteAllText((Join-Path $source $station), $state)
    [IO.File]::WriteAllText((Join-Path $source 'ignored.txt'), 'Not part of station data.')
    $original = @{}
    foreach ($name in $fixtureFiles) { $original[$name] = Get-YorikadoDigest (Join-Path $source $name) }

    Invoke-YorikadoOffline 'Backup' @('--backup', $backup, '--data-dir', $source)
    $digest = Get-YorikadoDigest $backup
    Invoke-YorikadoOffline 'Verification' @('--verify-backup', $backup)
    $zip = [IO.Compression.ZipFile]::OpenRead($backup)
    try {
        $names = @($zip.Entries | ForEach-Object { $_.FullName } | Sort-Object)
        if (($names -join ',') -cne "manifest.json,$station") { throw 'Unexpected single-station archive contents.' }
        $reader = [IO.StreamReader]::new($zip.GetEntry('manifest.json').Open())
        try { $manifest = $reader.ReadToEnd() }
        finally { $reader.Dispose() }
        if ($manifest -cnotmatch '"formatVersion"\s*:\s*1\b') { throw 'Missing backup format version 1.' }
    }
    finally { $zip.Dispose() }

    Invoke-YorikadoOffline 'Restore' @('--restore', $backup, '--data-dir', $target)
    $restored = Join-Path $target $station
    if ((Get-YorikadoDigest $restored) -ne $original[$station]) { throw 'Restored station differs from the original.' }
    $unexpected = Get-ChildItem -Force -LiteralPath $target | Where-Object { $_.Name -cnotin @($station, "$station.lock") }
    if ($unexpected) { throw 'Restore created unrelated files, credentials or profiles.' }
    Write-Output 'PASS single-station backup, verification and restore without operator, unrelated files or profiles.'

    [void][IO.Directory]::CreateDirectory($empty)
    Invoke-YorikadoOffline 'Existing empty directory' @('--restore', $backup, '--data-dir', $empty) -Refuse
    if ([IO.Directory]::GetFileSystemEntries($empty).Length) { throw 'Existing empty directory changed.' }
    Invoke-YorikadoOffline 'Nested target' @('--restore', $backup, '--data-dir', (Join-Path $source 'nested')) -Refuse
    if ([IO.Directory]::GetFileSystemEntries($source).Length -ne $fixtureFiles.Length) { throw 'Unexpected source changes.' }
    Write-Output 'PASS empty existing directory and nested target refused, no additional files in original.'
    Invoke-YorikadoOffline 'Existing backup' @('--backup', $backup, '--data-dir', $source) -Refuse
    Invoke-YorikadoOffline 'Source overwrite' @('--restore', $backup, '--data-dir', $source) -Refuse
    Invoke-YorikadoOffline 'Destination overwrite' @('--restore', $backup, '--data-dir', $target) -Refuse
    Invoke-YorikadoOffline 'Conflicting commands' @('--backup', $conflict, '--verify-backup', $backup, '--data-dir', $source) -Refuse
    if (Test-Path -LiteralPath $conflict) { throw 'Conflicting commands created a backup.' }
    if ((Get-YorikadoDigest $backup) -ne $digest -or (Get-YorikadoDigest $restored) -ne $original[$station]) {
        throw 'A refused operation changed an existing backup or destination.'
    }
    foreach ($name in $fixtureFiles) {
        if ((Get-YorikadoDigest (Join-Path $source $name)) -ne $original[$name]) { throw 'Source data changed.' }
    }
    Write-Output 'PASS archive, source and destination overwrite refused, conflicting commands refused.'

    foreach ($case in $cases) {
        $bad = Join-Path $root "$case.ybak"
        [IO.File]::Copy($backup, $bad)
        $zip = [IO.Compression.ZipFile]::Open($bad, [IO.Compression.ZipArchiveMode]::Update)
        try {
            switch ($case) {
                # Valid JSON of identical size, but a different digest. ZipArchive recomputes the CRC.
                'corrupt' { Set-YorikadoEntry $zip $station ($state.Replace([char]32, [char]9)) }
                'unsupported' {
                    $newer = $manifest -creplace '"formatVersion"\s*:\s*1\b', '"formatVersion":2'
                    Set-YorikadoEntry $zip 'manifest.json' $newer
                }
                'missing' { $zip.GetEntry($station).Delete() }
                'extra' { Set-YorikadoEntry $zip 'unexpected.txt' 'Unexpected entry.' }
            }
        }
        finally { $zip.Dispose() }
        Invoke-YorikadoOffline "$case verification" @('--verify-backup', $bad) -Refuse
        Invoke-YorikadoOffline "$case restore" @('--restore', $bad, '--data-dir', $absent) -Refuse
        if (Test-Path -LiteralPath $absent) { throw "$case restore created a destination." }
        Write-Output "PASS $case archive refused by verification and restore with no destination."
    }
}
finally {
    if (([IO.File]::GetAttributes($root) -band [IO.FileAttributes]::ReparsePoint) -eq 0) {
        foreach ($folder in $source, $target, $absent, $empty) {
            Remove-YorikadoFixture $folder ($fixtureFiles + @("$station.lock", "$station.tmp", 'unexpected.txt'))
        }
        $archives = @('single.ybak', 'conflict.ybak') + @($cases | ForEach-Object { "$_.ybak" })
        Remove-YorikadoFixture $root $archives
    }
}

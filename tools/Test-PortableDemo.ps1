# Windows PowerShell 5.1. Run from an interactive desktop against a clean extracted kit.
# Only this script, the supplied package and Windows inbox libraries are required.
using namespace System.Windows.Automation

[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PackageDirectory,
    [Parameter(Mandatory)] [string] $OutputDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$stage = 'environment'
$app = $null
$hostProcess = $null
$failed = $null

function Wait-PortableDemo([scriptblock] $Read) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($app.HasExited) { throw 'Unexpected client exit' }
        try {
            $result = & $Read
            if ($result) { return $result }
        }
        catch [ElementNotAvailableException] { } # WPF can replace a view while reading it.
        Start-Sleep -Milliseconds 70
    } while ($watch.Elapsed.TotalSeconds -lt 20)
    throw 'Timed out'
}

function Find-PortableNode([string] $Label, [switch] $ById, [switch] $Button, [int] $Index = 0) {
    $property = if ($ById) { [AutomationElement]::AutomationIdProperty } else { [AutomationElement]::NameProperty }
    $match = [PropertyCondition]::new($property, $Label)
    if ($Button) {
        $match = [AndCondition]::new([Condition[]]@($match,
            [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Button)))
    }
    foreach ($node in $window.FindAll([TreeScope]::Descendants, $match)) {
        if ($node.Current.ProcessId -ne $app.Id -or $node.Current.IsOffscreen) { continue }
        if ($Button -and !$node.Current.IsEnabled) { continue }
        if ($Index -eq 0) { return $node }
        $Index--
    }
}

function Invoke-PortableButton([string] $Label, [switch] $ById, [int] $Index = 0) {
    $button = Wait-PortableDemo { Find-PortableNode $Label -ById:$ById -Button -Index $Index }
    # Never repeat a click when the outcome is uncertain.
    $button.GetCurrentPattern([InvokePattern]::Pattern).Invoke()
}

function Wait-PortableLabel([string] $Label) {
    [void](Wait-PortableDemo { Find-PortableNode $Label })
}

function Get-PortableSeconds {
    $texts = [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Text)
    foreach ($node in $window.FindAll([TreeScope]::Descendants, $texts)) {
        if ($node.Current.ProcessId -ne $app.Id -or $node.Current.IsOffscreen) { continue }
        $value = $node.Current.Name
        if ($value -cmatch '^([0-9]{2}):([0-5][0-9]):([0-5][0-9])$') {
            return 3600 * [int]$Matches[1] + 60 * [int]$Matches[2] + [int]$Matches[3]
        }
    }
}

function Assert-PortableFrame([string] $Notice) {
    $app.Refresh()
    if ($app.HasExited -or $app.MainWindowHandle -ne $handle -or
        $window.Current.ProcessId -ne $app.Id -or $window.Current.IsOffscreen -or
        !(Find-PortableNode $labels.exit -Button) -or (Find-PortableNode 'login.code' -ById)) {
        throw 'Not the active test session'
    }
    if ($Notice -and !(Find-PortableNode $Notice)) { throw 'Simulation notice not visible' }
}

function Save-PortableFrame([string] $Name, [string] $Notice = '') {
    if ($Notice) { Wait-PortableLabel $Notice }
    Start-Sleep -Milliseconds 300 # Let the page or notice finish its entrance animation.
    Assert-PortableFrame $Notice
    $bounds = [PortableDemoFrame+Bounds]::new()
    if (![PortableDemoFrame]::GetClientRect($handle, [ref]$bounds)) { throw 'Missing client area' }
    $image = [Drawing.Bitmap]::new($bounds.Right, $bounds.Bottom)
    try {
        $graphics = [Drawing.Graphics]::FromImage($image)
        try {
            $target = $graphics.GetHdc()
            try {
                # PW_CLIENTONLY | PW_RENDERFULLCONTENT. No desktop or screen-copy fallback.
                if (![PortableDemoFrame]::PrintWindow($handle, $target, 3)) { throw 'Cannot render client' }
            }
            finally { $graphics.ReleaseHdc($target) }
        }
        finally { $graphics.Dispose() }
        Assert-PortableFrame $Notice
        $colors = [Collections.Generic.HashSet[int]]::new()
        for ($y = 1; $y -lt 18; $y++) {
            for ($x = 1; $x -lt 32; $x++) {
                [void]$colors.Add($image.GetPixel([int]($x * $image.Width / 32), [int]($y * $image.Height / 18)).ToArgb())
            }
        }
        if ($colors.Count -lt 12) { throw 'Blank test frame' }
        $image.Save((Join-Path $output $Name), [Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $image.Dispose() }
}

try {
    if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA' -or ![Environment]::UserInteractive) {
        throw 'Requires powershell.exe -STA on an interactive desktop'
    }
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
    if (!('PortableDemoFrame' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PortableDemoFrame {
    [StructLayout(LayoutKind.Sequential)]
    public struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr window, out Bounds size);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr target, uint flags);
}
'@
    }

    $stage = 'extracted package in TEMP with spaces and Cyrillic'
    $root = (Get-Item -LiteralPath $PackageDirectory).FullName
    if (!$root.StartsWith([IO.Path]::GetTempPath(), [StringComparison]::OrdinalIgnoreCase) -or
        !$root.Contains(' ') -or $root -notmatch '[\u0400-\u04ff]') { throw 'Unexpected extraction path' }
    $stage = 'clean package layout'
    $client = Join-Path $root 'Client'
    $exe = Join-Path $client 'Yorikado.exe'
    foreach ($relative in 'Client\Yorikado.exe', 'Client\coreclr.dll', 'Server\Yorikado.Server.exe') {
        if (![IO.File]::Exists((Join-Path $root $relative))) { throw 'Missing packaged file' }
    }
    if ((Test-Path -LiteralPath (Join-Path $client 'overrides')) -or
        (Test-Path -LiteralPath (Join-Path $root 'overrides')) -or
        (Get-ChildItem -LiteralPath $client -File -Filter 'Yorikado.LaunchStub*')) { throw 'Expected clean client' }
    $labels = Get-Content -LiteralPath (Join-Path $client 'Assets\ru.shell.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $shop = Get-Content -LiteralPath (Join-Path $client 'Assets\ru.commerce.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
    [void][IO.Directory]::CreateDirectory($output)
    Write-Output 'PASS clean Windows kit in TEMP with spaces and Cyrillic, no overrides or launch stub'

    $stage = 'standalone demo startup'
    $hostPath = Join-Path $root 'Yorikado Demo.exe'
    if (Test-Path -LiteralPath $hostPath) {
        $stage = 'one-click launch and child identity'
        $hostProcess = Start-Process -FilePath $hostPath -WorkingDirectory $output -PassThru -WindowStyle Hidden
        [void]$hostProcess.Handle
        $limit = [Diagnostics.Stopwatch]::StartNew()
        do {
            if ($hostProcess.HasExited) {throw 'Demo host closed early'}
            foreach ($candidate in Get-Process -Name Yorikado -ErrorAction SilentlyContinue) {
                if ($candidate.Path -ine $exe) {continue}
                $details = Get-CimInstance -ClassName Win32_Process -Filter "ProcessId=$($candidate.Id)"
                if ($details.ParentProcessId -ne $hostProcess.Id) {continue}
                $app = $candidate
                [void]$app.Handle
                if ($details.CommandLine -notmatch ' --demo --windowed --quick-start --locale (ru-RU|en-US)$') {
                    throw 'Unexpected flags from demo host'
                }
                $lang = $Matches[1].Substring(0,2)
                $labels = Get-Content -LiteralPath "$client\Assets\$lang.shell.json" -Raw -Encoding UTF8 | ConvertFrom-Json
                $shop = Get-Content -LiteralPath "$client\Assets\$lang.commerce.json" -Raw -Encoding UTF8 | ConvertFrom-Json
                break
            }
            if (!$app) { Start-Sleep -Milliseconds 100 }
        } while (!$app -and $limit.Elapsed.TotalSeconds -lt 15)
        if (!$app) {throw 'No matching client'}
    } else {
        $app = Start-Process -FilePath $exe -ArgumentList '--demo --windowed' -WorkingDirectory $root -WindowStyle Hidden -PassThru
    }
    [void]$app.Handle
    $window = Wait-PortableDemo {
        $app.Refresh()
        if ($app.MainWindowHandle -ne [IntPtr]::Zero) {
            $candidate = [AutomationElement]::FromHandle($app.MainWindowHandle)
            if ($candidate.Current.ProcessId -eq $app.Id -and !$candidate.Current.IsOffscreen) { $candidate }
        }
    }
    $handle = $app.MainWindowHandle
    $stage = 'packaged runtime'
    $runtime = Join-Path $client 'coreclr.dll'
    if (!($app.Modules | Where-Object { $_.FileName -ieq $runtime })) { throw 'Unexpected runtime' }
    if ($hostProcess) {
        if (!($hostProcess.Modules | Where-Object { $_.FileName -ieq $runtime })) {throw 'Host runtime mismatch'}
        $stage = 'demo opens on home without input'
        [void](Wait-PortableDemo { Find-PortableNode 'recent.breach' -Button -ById })
        if (Find-PortableNode 'login.codeTab' -ById) {throw 'Unexpected login'}
        Write-Output "PASS root demo EXE, home without input, $lang, fixed demo flags and both bundled runtimes"
        Invoke-PortableButton $labels.exit
        Wait-PortableLabel $labels.logout
        Invoke-PortableButton $labels.exit -Index 1
        [void](Wait-PortableDemo { Find-PortableNode 'login.codeTab' -Button -ById })
    } else {
        Write-Output 'PASS legacy demo entry with bundled runtime'
    }

    $stage = 'demo sign-in'
    Invoke-PortableButton 'login.codeTab' -ById
    Invoke-PortableButton 'login.demo' -ById
    [void](Wait-PortableDemo {
        $field = Find-PortableNode 'login.code' -ById
        $field -and $field.GetCurrentPattern([ValuePattern]::Pattern).Current.Value -ceq '070707'
    })
    Invoke-PortableButton 'login.submit' -ById
    $recent = Wait-PortableDemo { Find-PortableNode 'recent.breach' -Button -ById }
    if ($recent.Current.Name -cne 'Breach 07') { throw 'Unexpected demo catalog' }
    $currency = [string][char]0x00a0 + [char]0x20bd
    Wait-PortableLabel ('850' + $currency)
    $stage = 'live guest timer'
    $initial = Wait-PortableDemo { Get-PortableSeconds }
    $later = Wait-PortableDemo {
        $remaining = Get-PortableSeconds
        if ($remaining -gt 0 -and $remaining -lt $initial) { $remaining }
    }
    $stage = 'home frame'
    Save-PortableFrame '01-home.png'
    Write-Output "PASS UI Automation login, live timer $initial -> $later, home frame"

    $stage = 'game simulation'
    Invoke-PortableButton 'recent.breach' -ById
    [void](Wait-PortableDemo { Find-PortableNode $labels.returnPoster -Button })
    Invoke-PortableButton $labels.play
    Save-PortableFrame '02-game-demo.png' ($labels.demoLaunch + 'Breach 07')
    Write-Output 'PASS visible game simulation notice and frame for Breach 07'
    $stage = 'application simulation'
    Invoke-PortableButton $labels.apps
    Invoke-PortableButton 'app.discord' -ById
    Save-PortableFrame '03-app-demo.png' ($labels.demoLaunch + 'Discord')
    Write-Output 'PASS visible application simulation notice and frame for Discord'

    $stage = 'demo checkout'
    Invoke-PortableButton $labels.bar
    $add = $shop.'c.plus' + ' ' + [char]0x00b7 + ' '
    Invoke-PortableButton ($add + $shop.'c.cola')
    Invoke-PortableButton ($add + $shop.'c.burger')
    Wait-PortableLabel ('370' + $currency)
    $stage = 'demo checkout confirmation'
    Invoke-PortableButton $shop.'c.buy'
    Invoke-PortableButton $shop.'c.confirm'
    $stage = 'demo checkout balance and empty cart'
    Wait-PortableLabel $shop.'c.success'
    Wait-PortableLabel ('480' + $currency)
    Wait-PortableLabel $shop.'c.empty'
    Write-Output 'PASS demo cola and burger total 370, empty cart, balance 850 -> 480'

    $stage = 'demo extension'
    $before = Wait-PortableDemo { Get-PortableSeconds }
    $duration = [Diagnostics.Stopwatch]::StartNew()
    Invoke-PortableButton $labels.extend
    Invoke-PortableButton ($shop.'c.extend' -f ('180' + $currency))
    $stage = 'demo extension balance and clock'
    Wait-PortableLabel $shop.'c.extended'
    Wait-PortableLabel ('300' + $currency)
    $after = Wait-PortableDemo { Get-PortableSeconds }
    if ([Math]::Abs($after - $before + $duration.Elapsed.TotalSeconds - 3600) -gt 3) {
        throw 'Unexpected extension'
    }
    Write-Output 'PASS demo extension by one hour within three seconds of elapsed time, balance 480 -> 300'

    $stage = 'guest logout'
    Invoke-PortableButton $labels.exit
    Wait-PortableLabel $labels.logout
    # The first matching button belongs to the dock, the second to the dialog.
    Invoke-PortableButton $labels.exit -Index 1
    [void](Wait-PortableDemo { Find-PortableNode 'login.codeTab' -Button -ById })
    if (Get-PortableSeconds) { throw 'Guest clock still visible' }
    $stage = 'normal window close'
    if (!$app.CloseMainWindow() -or !$app.WaitForExit(8000) -or $app.ExitCode -ne 0) {
        throw 'Client did not close normally'
    }
    if ($hostProcess -and (!$hostProcess.WaitForExit(8000) -or $hostProcess.ExitCode -ne 0)) {throw 'Demo host exit'}
    Write-Output 'PASS guest logout, normal close of the owned WPF window and demo entry, exit 0'
}
catch { $failed = $stage }
finally {
    if ($hostProcess) { $hostProcess.Dispose() }
    if ($app) {
        try {
            if (!$app.HasExited) {
                [void]$app.CloseMainWindow()
                if (!$app.WaitForExit(5000)) {
                    $app.Kill()
                    if (!$app.WaitForExit(5000)) { throw 'Cleanup timed out' }
                }
            }
        }
        catch { $failed = 'owned test process cleanup' }
        finally { $app.Dispose() }
    }
}

if ($failed) {
    [Console]::Error.WriteLine("FAIL portable demo: $failed")
    exit 1
}

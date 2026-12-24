# Windows PowerShell 5.1 -STA. The caller owns the client and its lifetime.
using namespace System.Windows.Automation

param([string] $ClientPid, [ValidateSet('07', '08')][string] $StationId, [switch] $AppTests)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$WarningPreference = $ProgressPreference = 'SilentlyContinue'

function Get-StationWindow {
    $client.Refresh()
    $handle = $client.MainWindowHandle
    if ($handle -eq [IntPtr]::Zero) { return }
    if ($StationId -and $client.MainWindowTitle -cne ('Yorikado ' + [char]0x2014 + ' Station ' + $StationId)) { return }
    $root = [AutomationElement]::FromHandle($handle)
    if ($root.Current.ProcessId -eq $client.Id -and !$root.Current.IsOffscreen) { return $root }
}

function Find-StationNode([string] $Id, [switch] $IncludeHidden) {
    $match = [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, $Id)
    $node = $window.FindFirst([TreeScope]::Descendants, $match)
    if ($node -and $node.Current.ProcessId -eq $client.Id -and ($IncludeHidden -or !$node.Current.IsOffscreen)) {
        return $node
    }
}

function Read-StationLabel([string] $Id) {
    $node = Find-StationNode $Id
    if ($node) { return $node.Current.Name }
    return ''
}

function Test-StationButtonsDisabled {
    $match = [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Button)
    foreach ($node in $window.FindAll([TreeScope]::Descendants, $match)) {
        if ($node.Current.ProcessId -eq $client.Id -and !$node.Current.IsOffscreen -and $node.Current.IsEnabled) {
            return $false
        }
    }
    return $true
}

# The app fixture exposes exactly one executable card. Resolve everything under
# the already validated client HWND, never from a global UI Automation search.
function Test-StationApps([switch] $Stale) {
    $discord = Find-StationNode 'app.discord'
    if (!$discord -or $discord.Current.ControlType -ne [ControlType]::Button -or
        !(Find-StationNode 'station.remaining') -or (Find-StationNode 'login.code') -or
        !(Read-StationLabel 'station.id').EndsWith($StationId)) { return $false }
    if ($Stale) {
        return (Find-StationNode 'station.stale') -and !$discord.Current.IsEnabled -and
            (Test-StationButtonsDisabled)
    }
    return (Find-StationNode 'station.active') -and $discord.Current.IsEnabled
}

function Test-MissingStationApps {
    $steam = Find-StationNode 'app.steam'
    $telegram = Find-StationNode 'app.telegram'
    foreach ($card in $steam, $telegram) {
        if (!$card -or $card.Current.ControlType -ne [ControlType]::Button -or $card.Current.IsEnabled) {
            return $false
        }
    }
    # Match the full localized status. Keep this Windows PowerShell 5.1 script ASCII.
    return $steam.Current.Name -ceq [regex]::Unescape('Steam \u00b7 \u041d\u0435 \u0443\u0441\u0442\u0430\u043d\u043e\u0432\u043b\u0435\u043d\u043e') -and
        $telegram.Current.Name -ceq [regex]::Unescape('Telegram \u00b7 \u041d\u0435\u0434\u043e\u0441\u0442\u0443\u043f\u043d\u043e')
}

function Test-StationAppsLocked {
    if (!(Find-StationNode 'login.code') -or (!(Find-StationNode 'station.free') -and
        !(Find-StationNode 'station.issued'))) { return $false }
    foreach ($id in 'station.apps', 'app.discord', 'app.steam', 'app.telegram') {
        if (Find-StationNode $id -IncludeHidden) { return $false }
    }
    return $true
}

function Assert-StationFrame([string] $Kind) {
    if (!$StationId -or !$window -or (Find-StationNode 'login.code') -or
        !(Read-StationLabel 'station.id').EndsWith($StationId)) { throw 'Wrong client frame' }
    if ($Kind -eq 'active') {
        if (!(Find-StationNode 'station.active')) { throw 'Inactive client' }
    }
    elseif (!$AppTests -or !(Test-StationApps -Stale:($Kind -eq 'stale'))) { throw 'Wrong app frame' }
}

# Render only this harness's own client HWND. Never copy desktop pixels.
function Save-StationView([ValidateSet('active', 'apps', 'stale')] [string] $Kind) {
    if ($Kind -ne 'active') { Start-Sleep -Milliseconds 300 }
    $window = Get-StationWindow
    Assert-StationFrame $Kind
    if (!('StationFrame' -as [type])) {
        Add-Type -AssemblyName System.Drawing
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class StationFrame {
    [StructLayout(LayoutKind.Sequential)]
    public struct Bounds { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr window, out Bounds size);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr window, IntPtr target, uint flags);
}
'@
    }
    $bounds = [StationFrame+Bounds]::new()
    $handle = $client.MainWindowHandle
    if (![StationFrame]::GetClientRect($handle, [ref]$bounds)) { throw 'No test frame' }
    $image = [Drawing.Bitmap]::new($bounds.Right, $bounds.Bottom)
    try {
        $graphics = [Drawing.Graphics]::FromImage($image)
        try {
            $target = $graphics.GetHdc()
            try {
                if (![StationFrame]::PrintWindow($handle, $target, 3)) { throw 'Cannot render test client' }
            }
            finally { $graphics.ReleaseHdc($target) }
        }
        finally { $graphics.Dispose() }
        # Drop a frame if login or a change of window intervened during rendering.
        $window = Get-StationWindow
        if ($client.MainWindowHandle -ne $handle) { throw 'Changed client window' }
        Assert-StationFrame $Kind
        $file = Join-Path ([Environment]::CurrentDirectory) "wpf-$StationId-$Kind.png"
        $image.Save($file, [Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $image.Dispose() }
}

function Invoke-StationCheck([string] $Request) {
    $action = $Request
    if ($Request -cmatch '^ENTER ([0-9]{6})$') {
        $action = 'ENTER'
        $code = $Matches[1]
    }
    elseif ($Request -cmatch '^ACTIVE ([1-9][0-9]{0,5}) ((?:[01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9])$') {
        $action = 'ACTIVE'
        $limit = 60 * [int]$Matches[1]
        $deadline = $Matches[2]
    }
    elseif ($Request -ceq 'REJECT') { $code = '000000' }
    elseif ($Request -cnotin 'FREE', 'ISSUED', 'STALE', 'LOCKED') {
        if (!$AppTests -or !$StationId -or
            $Request -cnotin 'APPS', 'APPREADY', 'LAUNCH', 'MISSING', 'APPSTALE', 'APPLOCKED') {
            return 'FAIL command'
        }
    }

    $sent = $false
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($client.HasExited) { return 'FAIL client' }
        try {
            $window = Get-StationWindow
            if ($window) {
                switch ($action) {
                    'FREE' {
                        $submit = Find-StationNode 'login.submit'
                        if ((Find-StationNode 'station.free') -and $submit -and !$submit.Current.IsEnabled -and
                            !(Find-StationNode 'login.demo' -IncludeHidden) -and !(Find-StationNode 'login.phoneTab' -IncludeHidden)) {
                            return 'PASS'
                        }
                    }
                    'ISSUED' {
                        $submit = Find-StationNode 'login.submit'
                        $editor = Find-StationNode 'login.code'
                        if ((Find-StationNode 'station.issued') -and $editor -and $editor.Current.IsEnabled -and
                            $submit -and $submit.Current.IsEnabled) { return 'PASS' }
                    }
                    { $_ -eq 'REJECT' -or $_ -eq 'ENTER' } {
                        if ($sent) {
                            if (![string]::IsNullOrWhiteSpace((Read-StationLabel 'login.error'))) { return 'PASS' }
                            break
                        }
                        $editor = Find-StationNode 'login.code'
                        if (!$editor -or !$editor.Current.IsEnabled) { break }
                        $value = $editor.GetCurrentPattern([ValuePattern]::Pattern)
                        if ($value.Current.IsReadOnly) { break }
                        if ($value.Current.Value -cne $code) { $value.SetValue($code) }
                        if ($value.Current.Value -cne $code) { break }
                        $submit = Find-StationNode 'login.submit'
                        if (!$submit -or !$submit.Current.IsEnabled) { break }
                        $invoke = $submit.GetCurrentPattern([InvokePattern]::Pattern)
                        # Never retry a submission if its result is uncertain.
                        $sent = $true
                        $invoke.Invoke()
                        if ($action -eq 'ENTER') { return 'PASS' }
                    }
                    'ACTIVE' {
                        if (!(Find-StationNode 'station.active')) { break }
                        if ((Read-StationLabel 'station.deadline') -cne $deadline) { break }
                        $left = Read-StationLabel 'station.remaining'
                        if ($left -cmatch '^([0-9]{2}):([0-5][0-9]):([0-5][0-9])$') {
                            $seconds = 3600 * [int]$Matches[1] + 60 * [int]$Matches[2] + [int]$Matches[3]
                            if ($seconds -ge ($limit - 90) -and $seconds -le $limit) { return 'PASS' }
                        }
                    }
                    'APPS' {
                        if (Test-StationApps) { return 'PASS' }
                        if ($sent -or !(Find-StationNode 'station.active') -or (Find-StationNode 'app.discord')) { break }
                        $navigate = Find-StationNode 'station.apps'
                        if (!$navigate -or !$navigate.Current.IsEnabled) { break }
                        $invoke = $navigate.GetCurrentPattern([InvokePattern]::Pattern)
                        $sent = $true
                        $invoke.Invoke()
                    }
                    'APPREADY' {
                        # After a reconnect the page must recover without a navigation click.
                        if (Test-StationApps) { return 'PASS' }
                    }
                    'MISSING' {
                        if ((Test-StationApps) -and (Test-MissingStationApps)) { return 'PASS' }
                    }
                    'LAUNCH' {
                        # No caller-selected control, no deferred launch, no retries.
                        if (!(Test-StationApps) -or !(Test-MissingStationApps)) { return 'FAIL app state' }
                        $discord = Find-StationNode 'app.discord'
                        if (!$discord -or !$discord.Current.IsEnabled) { return 'FAIL app state' }
                        $invoke = $discord.GetCurrentPattern([InvokePattern]::Pattern)
                        $sent = $true
                        $invoke.Invoke()
                        return 'PASS'
                    }
                    'APPSTALE' {
                        if (Test-StationApps -Stale) { return 'PASS' }
                    }
                    'APPLOCKED' {
                        if (Test-StationAppsLocked) { return 'PASS' }
                    }
                    'LOCKED' {
                        $editor = Find-StationNode 'login.code'
                        if ((Find-StationNode 'station.stale') -and $editor -and !$editor.Current.IsEnabled -and
                            (Test-StationButtonsDisabled)) { return 'PASS' }
                    }
                    'STALE' {
                        if ((Find-StationNode 'station.stale') -and (Find-StationNode 'station.remaining') -and
                            (Test-StationButtonsDisabled)) { return 'PASS' }
                    }
                }
            }
        }
        catch [ElementNotAvailableException] {
            # WPF can replace controls while a query is in progress.
            if ($action -eq 'LAUNCH' -or ($sent -and $action -eq 'ENTER')) { return 'FAIL invoke' }
        }
        Start-Sleep -Milliseconds 80
    } while ($watch.Elapsed.TotalSeconds -lt 20)
    return 'FAIL timeout'
}

$client = $null
$ready = $false
try {
    if ([Threading.Thread]::CurrentThread.ApartmentState -eq 'STA' -and $ClientPid -cmatch '^[1-9][0-9]*$') {
        Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
        $client = [Diagnostics.Process]::GetProcessById([int]$ClientPid)
        [void]$client.Handle
        $ready = $true
    }
}
catch { $ready = $false }

# Only a fixed, non-sensitive result goes over the protocol, including on errors.
try {
    while ($null -ne ($line = [Console]::ReadLine())) {
        $reply = 'FAIL driver'
        if ($line -ceq 'QUIT') {
            # With an assigned station, close only the identified WPF window and verify its exit.
            if (!$StationId) { $reply = 'PASS' }
            elseif ($ready) {
                try {
                    if ((Get-StationWindow) -and $client.CloseMainWindow() -and
                        $client.WaitForExit(7000) -and $client.ExitCode -eq 0) { $reply = 'PASS' }
                }
                catch { $reply = 'FAIL close' }
            }
        }
        elseif ($ready -and $StationId -and $line -ceq 'CAPTURE') {
            try { Save-StationView 'active'; $reply = 'PASS' }
            catch { $reply = 'FAIL capture' }
        }
        elseif ($ready -and $AppTests -and $StationId -and $line -cin 'CAPTUREAPPS', 'CAPTURESTALE') {
            try {
                if ($line -ceq 'CAPTUREAPPS') { Save-StationView 'apps' }
                else { Save-StationView 'stale' }
                $reply = 'PASS'
            }
            catch { $reply = 'FAIL capture' }
        }
        elseif ($ready) {
            try { $reply = Invoke-StationCheck $line }
            catch { $reply = 'FAIL automation' }
        }
        [Console]::WriteLine($reply)
        [Console]::Out.Flush()
        if ($line -ceq 'QUIT') { break }
    }
}
finally {
    if ($null -ne $client) { $client.Dispose() }
}

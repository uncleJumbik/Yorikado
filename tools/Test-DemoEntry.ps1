# Run in an interactive Windows PowerShell 5.1 session. Supply only a trusted
# test stub which appends one line to launches.txt beside its own executable.
using namespace System.Windows.Automation

[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PackageDirectory,
    [Parameter(Mandatory)] [string] $StubPath,
    [switch] $CheckStationFlags
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA' -or ![Environment]::UserInteractive) {
    throw 'Windows UI Automation requires an interactive desktop. Run powershell.exe -STA.'
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

$source = (Get-Item -LiteralPath $PackageDirectory).FullName
$stub = Get-Item -LiteralPath $StubPath
if ($stub.PSIsContainer -or $stub.Name -ne 'Yorikado.LaunchStub.exe') { throw 'Expected a test stub EXE.' }
if (!(Test-Path -LiteralPath (Join-Path $source 'Yorikado.exe') -PathType Leaf)) { throw 'Missing packaged Yorikado.exe.' }
if (Test-Path -LiteralPath (Join-Path $source 'overrides')) { throw 'Use a clean package without overrides.' }
$work = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot ('..\artifacts\demo entry ' + [guid]::NewGuid().ToString('N'))))
if ($work.StartsWith($source.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Package contains the test workspace.' }
$client = Join-Path $work 'Portable client'
$probe = Join-Path $work 'Launch probe'
$log = Join-Path $probe 'launches.txt'
$overrides = Join-Path $client 'overrides'
$assets = Join-Path $client 'Assets'
Write-Output "Test workspace: $work"
[void][IO.Directory]::CreateDirectory($probe)
Copy-Item -LiteralPath $source -Destination $client -Recurse -Force
# Copy only the stub and its own framework-dependent apphost files.
foreach ($suffix in '.exe', '.dll', '.deps.json', '.runtimeconfig.json') {
    $file = Join-Path $stub.DirectoryName ($stub.BaseName + $suffix)
    if (Test-Path -LiteralPath $file -PathType Leaf) { Copy-Item -LiteralPath $file -Destination $probe }
}
$target = Join-Path $probe $stub.Name
$exe = Join-Path $client 'Yorikado.exe'
$pe = [IO.File]::ReadAllBytes($exe)
if ([BitConverter]::ToUInt16($pe, [BitConverter]::ToInt32($pe, 60) + 4) -ne 0x8664) { throw 'Expected an x64 apphost.' }
Write-Output "Windows x64, EXE SHA256 $((Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash)"

function Get-YorikadoPosterHash([string] $Folder) {
    $flags = "--demo --visual-test --screen 11 --output $Folder"
    $render = Start-Process -FilePath $exe -ArgumentList $flags -WorkingDirectory $work -WindowStyle Hidden -Wait -PassThru
    if ($render.ExitCode -ne 0) { throw "Poster export failed in $Folder." }
    (Get-FileHash -LiteralPath (Join-Path $work "$Folder\11-feature.png") -Algorithm SHA256).Hash
}
$cleanPoster = Get-YorikadoPosterHash 'clean'

$ru = Get-Content -LiteralPath (Join-Path $assets 'ru.shell.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$catalog = Get-Content -LiteralPath (Join-Path $assets 'catalog.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$breach = $catalog.games | Where-Object { $_.id -eq 'breach' }
if ($breach.name -ne 'Breach 07') { throw 'Expected the bundled Breach 07 entry.' }
$breach.name = 'Local override marker'
[void][IO.Directory]::CreateDirectory((Join-Path $overrides 'art'))
[IO.File]::WriteAllText((Join-Path $overrides 'catalog.json'), ($catalog | ConvertTo-Json -Depth 10))
$map = @{ breach = $target; ember = $target; discord = $target }
foreach ($config in 'launchers.json', 'station-07.launchers.json', 'station-08.launchers.json') {
    [IO.File]::WriteAllText((Join-Path $overrides $config), ($map | ConvertTo-Json))
}
Write-Output 'PASS standalone and station 07/08 lists configured with the launch probe only.'
Copy-Item -LiteralPath (Join-Path $assets 'art\login.png') -Destination (Join-Path $overrides 'art\breach-wide.png')

function Get-YorikadoOverrideState {
    $files = Get-ChildItem -LiteralPath $overrides -File -Force -Recurse | Sort-Object FullName
    ($files | ForEach-Object { $_.FullName + ' ' + (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }) -join '|'
}
function Get-YorikadoLaunchCount {
    if (![IO.File]::Exists($log)) { return 0 }
    return [IO.File]::ReadAllLines($log).Length
}
function Wait-YorikadoValue([string] $Description, [scriptblock] $Read) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    do {
        if ($app.HasExited) { throw "Client exited while waiting for $Description." }
        try {
            $value = & $Read
            if ($value) { return $value }
        }
        catch [ElementNotAvailableException] { } # WPF can replace a view during a query.
        Start-Sleep -Milliseconds 80
    } while ($watch.Elapsed.TotalSeconds -lt 15)
    throw "Timeout waiting for $Description in process $($app.Id)."
}

function Get-YorikadoButton([string] $Label, [switch] $ById) {
    $property = if ($ById) { [AutomationElement]::AutomationIdProperty } else { [AutomationElement]::NameProperty }
    $match = [AndCondition]::new([Condition[]]@(
        [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Button),
        [PropertyCondition]::new($property, $Label)))
    Wait-YorikadoValue $Label {
        $node = $window.FindFirst([TreeScope]::Descendants, $match)
        if ($node -and $node.Current.ProcessId -eq $app.Id -and $node.Current.IsEnabled -and !$node.Current.IsOffscreen) { $node }
    }
}
function Invoke-YorikadoButton($Button) {
    $Button.GetCurrentPattern([InvokePattern]::Pattern).Invoke()
}
function Confirm-YorikadoAction([string] $Name, [int] $Count) {
    if ($Demo) {
        if (!$ru.demoLaunch) { throw 'Missing simulation text.' }
        $text = $ru.demoLaunch + $Name
        $toast = [PropertyCondition]::new([AutomationElement]::NameProperty, $text)
        Wait-YorikadoValue "visible demo toast for $Name" {
            $item = $window.FindFirst([TreeScope]::Descendants, $toast)
            $item -and !$item.Current.IsOffscreen
        } | Out-Null
        Write-Output "Visible simulation notice for $Name."
    }
    else {
        Wait-YorikadoValue "launch marker for $Name" { (Get-YorikadoLaunchCount) -eq $Count } | Out-Null
    }
}

function Get-YorikadoTimeLeft {
    $match = [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Text)
    foreach ($node in $window.FindAll([TreeScope]::Descendants, $match)) {
        $label = $node.Current.Name
        if ($label -match '^\d\d:\d\d:\d\d$' -and !$node.Current.IsOffscreen) {
            return [TimeSpan]::ParseExact($label, 'c', [Globalization.CultureInfo]::InvariantCulture).TotalSeconds
        }
    }
}

function Test-YorikadoEntry([switch] $Demo, [switch] $Mixed) {
    $flags = if ($Demo) { '--demo --windowed' } else { '--windowed' }
    if ($Mixed) { $flags += ' --station 07 --port 0' }
    $before = Get-YorikadoLaunchCount
    $app = Start-Process -FilePath $exe -ArgumentList $flags -WorkingDirectory $work -WindowStyle Hidden -PassThru
    try {
        [void]$app.Handle # Keep a process handle for ExitCode after the WPF window closes.
        # Only the main window of this exact process, never the desktop or a title match.
        $window = Wait-YorikadoValue 'main window' {
            $app.Refresh()
            if ($app.MainWindowHandle -ne [IntPtr]::Zero) {
                $candidate = [AutomationElement]::FromHandle($app.MainWindowHandle)
                if ($candidate.Current.ProcessId -eq $app.Id) { $candidate }
            }
        }
        Invoke-YorikadoButton (Get-YorikadoButton 'login.codeTab' -ById)
        Invoke-YorikadoButton (Get-YorikadoButton 'login.demo' -ById)
        $code = [PropertyCondition]::new([AutomationElement]::AutomationIdProperty, 'login.code')
        Wait-YorikadoValue 'filled demo code' {
            $field = $window.FindFirst([TreeScope]::Descendants, $code)
            $field -and $field.GetCurrentPattern([ValuePattern]::Pattern).Current.Value -eq '070707'
        } | Out-Null
        Invoke-YorikadoButton (Get-YorikadoButton 'login.submit' -ById)
        $recent = Get-YorikadoButton 'recent.breach' -ById
        $expected = if ($Demo) { 'Breach 07' } else { $breach.name }
        if ($recent.Current.Name -cne $expected) { throw "Unexpected catalog in $flags." }
        $start = Wait-YorikadoValue 'session timer' { Get-YorikadoTimeLeft }
        $later = Wait-YorikadoValue 'decreasing session timer' {
            $seconds = Get-YorikadoTimeLeft
            if ($seconds -gt 0 -and $seconds -lt $start) { $seconds }
        }
        Invoke-YorikadoButton $recent
        Get-YorikadoButton $ru.returnPoster | Out-Null
        Invoke-YorikadoButton (Get-YorikadoButton $ru.play)
        Confirm-YorikadoAction $expected ($before + 1)
        Invoke-YorikadoButton (Get-YorikadoButton $ru.apps)
        Invoke-YorikadoButton (Get-YorikadoButton 'Discord')
        Confirm-YorikadoAction 'Discord' ($before + 2)
        Invoke-YorikadoButton (Get-YorikadoButton $ru.exit)
        # Both the dock and the confirmation window contain an Exit button.
        $exitMatch = [AndCondition]::new([Condition[]]@(
            [PropertyCondition]::new([AutomationElement]::ControlTypeProperty, [ControlType]::Button),
            [PropertyCondition]::new([AutomationElement]::NameProperty, $ru.exit)))
        $confirm = Wait-YorikadoValue 'logout confirmation' {
            $buttons = $window.FindAll([TreeScope]::Descendants, $exitMatch)
            if ($buttons.Count -eq 2) { $buttons[1] }
        }
        Invoke-YorikadoButton $confirm
        Get-YorikadoButton 'login.codeTab' -ById | Out-Null
    }
    finally {
        if (!$app.HasExited) {
            [void]$app.CloseMainWindow()
            if (!$app.WaitForExit(5000)) { $app.Kill(); throw "Client did not close normally in $flags." }
        }
        $status = $app.ExitCode
        $app.Dispose()
    }
    if ($status -ne 0) { throw "Client exited with $status in $flags." }
    Start-Sleep -Milliseconds 1000
    $actual = (Get-YorikadoLaunchCount) - $before
    $wanted = if ($Demo) { 0 } else { 2 }
    if ($actual -ne $wanted) { throw "Expected $wanted stub calls, observed $actual in $flags." }
    if ((Get-YorikadoOverrideState) -cne $initial) { throw "Overrides changed in $flags." }
    Write-Output "PASS $flags, login, timer $start -> $later, logout, catalog '$expected', $actual stub calls, unchanged overrides."
}

$initial = Get-YorikadoOverrideState
if ((Get-YorikadoPosterHash 'configured') -cne $cleanPoster) { throw 'Local catalog or artwork changed the demo poster.' }
if ((Get-YorikadoLaunchCount) -ne 0 -or (Get-YorikadoOverrideState) -cne $initial) { throw 'Visual mode had side effects.' }
Write-Output "PASS identical screen 11 before and after overrides, SHA256 $cleanPoster"
Test-YorikadoEntry
Test-YorikadoEntry -Demo
if ($CheckStationFlags) { Test-YorikadoEntry -Demo -Mixed }

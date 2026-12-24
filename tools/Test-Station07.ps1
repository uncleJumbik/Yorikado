#requires -Version 5.1
# Run against an unpacked self-contained Windows x64 release, not a live server.
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $PackageDirectory)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
. "$PSScriptRoot\Start-TestProcess.ps1"

$servers = @(Get-ChildItem -LiteralPath $PackageDirectory -Recurse -File -Filter 'Yorikado.Server.exe')
if ($servers.Count -ne 1) { throw 'Expected exactly one packaged Yorikado.Server.exe.' }
$exe = $servers[0]
$desk = '/api/desk/07'
$station = '/api/stations/07'

function Start-YorikadoServer([switch] $Setup) {
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $exe.FullName
    $info.WorkingDirectory = $data
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.Arguments = if ($Setup) { '--setup-operator --data-dir "{0}"' -f $data }
                      else { '--data-dir "{0}" --port 0' -f $data }
    return Start-YorikadoTestProcess $info
}

function Stop-YorikadoServer($Child) {
    if (!$Child) { return }
    try {
        if (!$Child.HasExited) {
            $Child.Kill()
            if (!$Child.WaitForExit(10000)) { throw 'Test server did not stop.' }
        }
    }
    finally { $Child.Dispose() }
}

# Setup must never receive the password in arguments, environment or a file.
function Test-YorikadoStartup([string] $Secret, [switch] $Success, [string] $Confirmation = $Secret) {
    $probe = Start-YorikadoServer -Setup:([bool]$Secret)
    try {
        $stdout = $probe.StandardOutput.ReadToEndAsync()
        $stderr = $probe.StandardError.ReadToEndAsync()
        try {
            if ($Secret) {
                $probe.StandardInput.WriteLine($Secret)
                $probe.StandardInput.WriteLine($Confirmation)
            }
            $probe.StandardInput.Close()
        }
        catch [IO.IOException] {
            # A second setup may refuse to read stdin and close the pipe immediately.
            if ($Success) { throw 'Could not provide setup input.' }
        }
        if (!$probe.WaitForExit(30000)) { throw 'Timeout checking startup policy.' }
        $output = $stdout.Result + $stderr.Result
        if ($output.Contains('YORIKADO_URL=') -or ($Secret -and $output.Contains($Secret)) -or
            ($Confirmation -and $output.Contains($Confirmation))) { throw 'Unexpected setup output.' }
        if (($probe.ExitCode -eq 0) -ne $Success.IsPresent) {
            throw "Unexpected server probe exit $($probe.ExitCode) (setup=$([bool]$Secret), expected success=$($Success.IsPresent))."
        }
    }
    finally { Stop-YorikadoServer $probe }
}

function Wait-YorikadoListener($Child) {
    $Child.StandardInput.Close()
    [void]$Child.StandardError.BaseStream.CopyToAsync([IO.Stream]::Null)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.ElapsedMilliseconds -lt 30000) {
        $read = $Child.StandardOutput.ReadLineAsync()
        if (!$read.Wait([int][Math]::Max(1L, 30000L - $timer.ElapsedMilliseconds))) { break }
        $line = $read.Result
        if ($null -eq $line) { throw 'Server exited before announcing its URL.' }
        if ($line -cmatch '^YORIKADO_URL=(http://127\.0\.0\.1:[0-9]{1,5})$') {
            $url = [uri]::new($Matches[1])
            [void]$Child.StandardOutput.BaseStream.CopyToAsync([IO.Stream]::Null)
            $listeners = @(Get-NetTCPConnection -State Listen -OwningProcess $Child.Id -ErrorAction Stop)
            foreach ($socket in $listeners) {
                if (![Net.IPAddress]::IsLoopback([Net.IPAddress]$socket.LocalAddress)) {
                    throw 'Server opened a non-loopback listener.'
                }
            }
            if ($url.Port -lt 1 -or !($listeners | Where-Object { $_.LocalAddress -eq $url.Host -and $_.LocalPort -eq $url.Port })) {
                throw 'Announced port does not belong to the newly started server.'
            }
            return $url
        }
    }
    throw 'Timed out waiting for the loopback URL.'
}

function New-YorikadoClient([Net.CookieContainer] $Cookies = [Net.CookieContainer]::new()) {
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.CookieContainer = $Cookies
    $client = [Net.Http.HttpClient]::new($handler)
    $client.BaseAddress = $url
    $client.Timeout = [TimeSpan]::FromSeconds(10)
    return $client
}

# Use a fresh request each time. In particular no CSRF headers carry over to the guest.
function Invoke-YorikadoApi(
    [string] $Path, [hashtable] $Body, [int[]] $Expected = @(200), [switch] $Page,
    [switch] $Post, [string] $Token, $Client = $http
) {
    $method = if ($Post -or $null -ne $Body) { [Net.Http.HttpMethod]::Post } else { [Net.Http.HttpMethod]::Get }
    $request = [Net.Http.HttpRequestMessage]::new($method, $Path)
    $response = $null
    try {
        if ($Token) { $request.Headers.Add('X-CSRF-TOKEN', $Token) }
        if ($null -ne $Body) {
            $request.Content = [Net.Http.StringContent]::new(($Body | ConvertTo-Json -Compress), [Text.Encoding]::UTF8, 'application/json')
        }
        $response = $Client.SendAsync($request).GetAwaiter().GetResult()
        $status = [int]$response.StatusCode
        if ($status -notin $Expected) { throw "HTTP $status instead of $Expected at $Path." }
        if ($status -eq 302 -and [uri]::new($url, $response.Headers.Location) -ne [uri]::new($url, '/login')) {
            throw 'Unexpected login redirect.'
        }
        if ($status -ne 200) { return }
        $raw = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        if ($Page) {
            if ([string]::IsNullOrWhiteSpace($raw)) { throw "Empty page at $Path." }
            return
        }
        try { return ($raw | ConvertFrom-Json) }
        catch { throw "Invalid JSON at $Path." }
    }
    finally {
        if ($response) { $response.Dispose() }
        $request.Dispose()
    }
}

function Get-YorikadoToken {
    $value = (Invoke-YorikadoApi '/api/auth/token').token
    if ([string]::IsNullOrWhiteSpace($value)) { throw 'Missing CSRF token.' }
    return $value
}

function Connect-YorikadoDesk([switch] $NegativeChecks) {
    $token = Get-YorikadoToken
    $login = '/api/auth/login'
    if ($NegativeChecks) {
        Invoke-YorikadoApi $login @{ password = $password } -Expected 403
        Invoke-YorikadoApi $login @{ password = $password } -Token 'invalid' -Expected 403
        Invoke-YorikadoApi $login @{ password = $otherPassword } -Token $token -Expected 401
        Invoke-YorikadoApi $desk -Expected 401
    }
    Invoke-YorikadoApi $login @{ password = $password } -Token $token -Expected 204
    Invoke-YorikadoApi '/' -Page
    return Get-YorikadoToken
}

# Copy cookie values, never cookie objects shared with the logout response.
# Prove the snapshot works before testing revocation against the same snapshot.
function Copy-YorikadoSession {
    $copy = [Net.CookieContainer]::new()
    $endpoint = [uri]::new($url, $desk)
    foreach ($cookie in $jar.GetCookies($endpoint)) {
        $copy.Add($endpoint, [Net.Cookie]::new($cookie.Name, $cookie.Value, $cookie.Path))
    }
    $check = New-YorikadoClient $copy
    try { $null = Invoke-YorikadoApi $desk -Client $check }
    finally { $check.Dispose() }
    return $copy
}

function Assert-YorikadoRevoked($Cookies) {
    $check = New-YorikadoClient $Cookies
    try { Invoke-YorikadoApi $desk -Client $check -Expected 401 }
    finally { $check.Dispose() }
}

function Assert-YorikadoViews([string] $Status, $Snapshot) {
    $front = Invoke-YorikadoApi $desk
    $guest = Invoke-YorikadoApi $station -Client $guestHttp
    foreach ($view in $Snapshot, $front, $guest) {
        if ($view.stationId -cne '07' -or $view.status -cne $Status -or
            $view.revision -ne $Snapshot.revision -or $view.sessionId -ne $Snapshot.sessionId -or
            $view.minutes -ne $Snapshot.minutes -or $view.endsAtUtc -ne $Snapshot.endsAtUtc) {
            throw "State mismatch while expecting $Status."
        }
    }
    if ($guest.PSObject.Properties['code'] -and $null -ne $guest.code) { throw 'Code disclosed to the station.' }
    if ($Status -eq 'issued') {
        if ($front.code -isnot [string] -or $front.code -cnotmatch '^[0-9]{6}$') { throw 'Invalid issue code.' }
    }
    elseif ($front.PSObject.Properties['code'] -and $null -ne $front.code) { throw 'Desk retained a stale code.' }
    return $front
}

function Assert-YorikadoReplay {
    $repeat = Invoke-YorikadoApi "$desk/commands" $extension -Token $csrf
    if ($repeat.replayed -ne $true -or $repeat.state.revision -ne $extended.revision -or
        $repeat.state.endsAtUtc -ne $extended.endsAtUtc) { throw 'Extension replay changed its result.' }
    $null = Assert-YorikadoViews 'active' $extended
}

function Test-YorikadoVisit {
    Invoke-YorikadoApi '/login' -Page
    Invoke-YorikadoApi '/' -Expected 302
    Invoke-YorikadoApi $desk -Expected 401
    Invoke-YorikadoApi '/station/07' -Page -Client $guestHttp
    Invoke-YorikadoApi '/client.js' -Page
    Invoke-YorikadoApi '/style.css' -Page
    Invoke-YorikadoApi '/api/stations/08' -Expected 404
    Invoke-YorikadoApi '/station-07.json' -Expected 404
    Invoke-YorikadoApi '/operator.json' -Expected 404
    $initial = Invoke-YorikadoApi $station -Client $guestHttp
    $command = @{
        action = 'issue'; minutes = 60; expectedRevision = $initial.revision; operationId = [guid]::NewGuid().ToString()
    }
    Invoke-YorikadoApi "$desk/commands" $command -Expected 401
    Invoke-YorikadoApi "$station/commands" $command -Client $guestHttp -Expected @(400, 403)

    Invoke-YorikadoApi '/desk.html' -Expected 404
    $csrf = Connect-YorikadoDesk -NegativeChecks
    $authCookie = $jar.GetCookies($url)['Yorikado.Operator']
    if (!$authCookie -or !$authCookie.HttpOnly) { throw 'Expected an HttpOnly operator cookie.' }
    $http.DefaultRequestHeaders.Add('Origin', 'http://127.0.0.1:1')
    Invoke-YorikadoApi $desk -Expected 403
    [void]$http.DefaultRequestHeaders.Remove('Origin')
    $http.DefaultRequestHeaders.Host = 'localhost'
    Invoke-YorikadoApi $desk -Expected 403
    $http.DefaultRequestHeaders.Host = $null
    Invoke-YorikadoApi "$desk/commands" $command -Expected 403
    Invoke-YorikadoApi "$desk/commands" $command -Token 'invalid' -Expected 403
    $free = Assert-YorikadoViews 'free' $initial
    if ($null -ne $free.sessionId) { throw 'Fresh station already has a session.' }
    $issue = Invoke-YorikadoApi "$desk/commands" $command -Token $csrf
    $issued = Assert-YorikadoViews 'issued' $issue.state
    if ($issue.replayed -ne $false -or $issued.minutes -ne 60 -or $issued.revision -le $free.revision -or
        !$issued.sessionId -or [guid]$issued.sessionId -eq [guid]::Empty) { throw 'Issue failed.' }

    $redeem = Invoke-YorikadoApi "$station/commands" -Client $guestHttp -Body @{
        action = 'redeem'; code = $issued.code; sessionId = $issued.sessionId
        expectedRevision = $issued.revision; operationId = [guid]::NewGuid().ToString()
    }
    $active = Assert-YorikadoViews 'active' $redeem.state
    if ($redeem.state.PSObject.Properties['code'] -and $null -ne $redeem.state.code) { throw 'Redeem disclosed a code.' }
    if ($redeem.replayed -ne $false -or $active.sessionId -ne $issued.sessionId -or $active.revision -le $issued.revision -or
        $active.minutes -ne 60 -or $active.remainingSeconds -le 0 -or $active.remainingSeconds -gt 3600 -or
        ([datetimeoffset]$active.endsAtUtc - [datetimeoffset]$active.startedAtUtc).TotalSeconds -ne 3600) { throw 'Redeem failed.' }

    $extension = @{
        action = 'extend'; minutes = 30; sessionId = $active.sessionId
        expectedRevision = $active.revision; operationId = [guid]::NewGuid().ToString()
    }
    $close = $extension.Clone()
    $close.action = 'end'
    $close.Remove('minutes')
    foreach ($attempt in $extension, $close) {
        Invoke-YorikadoApi "$desk/commands" $attempt -Client $guestHttp -Expected 401
        Invoke-YorikadoApi "$station/commands" $attempt -Client $guestHttp -Expected 400
    }
    $null = Assert-YorikadoViews 'active' $active
    $result = Invoke-YorikadoApi "$desk/commands" $extension -Token $csrf
    $extended = $result.state
    if ($result.replayed -ne $false -or $extended.minutes -ne 90 -or $extended.sessionId -ne $active.sessionId -or
        $extended.revision -le $active.revision -or $extended.startedAtUtc -ne $active.startedAtUtc -or
        ([datetimeoffset]$extended.endsAtUtc - [datetimeoffset]$active.endsAtUtc).TotalSeconds -ne 1800) { throw 'Extension failed.' }
    Assert-YorikadoReplay
    $stale = $extension.Clone()
    $stale.operationId = [guid]::NewGuid().ToString()
    Invoke-YorikadoApi "$desk/commands" $stale -Token $csrf -Expected 409
    $null = Assert-YorikadoViews 'active' $extended

    Invoke-YorikadoApi '/api/auth/logout' -Post -Expected 403
    $saved = Copy-YorikadoSession
    Invoke-YorikadoApi '/api/auth/logout' -Post -Token $csrf -Expected 204
    Invoke-YorikadoApi $desk -Expected 401
    Assert-YorikadoRevoked $saved
    $csrf = Connect-YorikadoDesk
    $null = Assert-YorikadoViews 'active' $extended
    return @{ Session = (Copy-YorikadoSession); Visit = $extended; Extension = $extension }
}

function Test-YorikadoRestart($Checkpoint) {
    $extended = $Checkpoint.Visit
    $extension = $Checkpoint.Extension
    Assert-YorikadoRevoked $Checkpoint.Session
    Invoke-YorikadoApi $desk -Expected 401
    $csrf = Connect-YorikadoDesk
    $restored = Assert-YorikadoViews 'active' $extended
    if ($restored.startedAtUtc -ne $extended.startedAtUtc -or $restored.remainingSeconds -le 0 -or
        $restored.remainingSeconds -gt $extended.remainingSeconds) { throw 'Session clock changed after restart.' }
    Assert-YorikadoReplay
    $end = Invoke-YorikadoApi "$desk/commands" -Token $csrf -Body @{
        action = 'end'; sessionId = $restored.sessionId; expectedRevision = $restored.revision
        operationId = [guid]::NewGuid().ToString()
    }
    $final = Assert-YorikadoViews 'free' $end.state
    if ($end.replayed -ne $false -or $final.revision -le $restored.revision -or
        $null -ne $final.sessionId -or $final.remainingSeconds -ne 0) { throw 'Closing the station failed.' }
}

# No existing data directory is accepted. Cleanup is non-recursive and allowlisted.
$folder = Join-Path ([IO.Path]::GetTempPath()) ('Yorikado 07 ' + [guid]::NewGuid().ToString('N'))
$data = (New-Item -ItemType Directory -Path $folder).FullName
try {
    $password = [guid]::NewGuid().ToString('N')
    $otherPassword = [guid]::NewGuid().ToString('N')
    Test-YorikadoStartup
    Test-YorikadoStartup -Secret ($password.Substring(0, 9))
    Test-YorikadoStartup -Secret $password -Confirmation $otherPassword
    Test-YorikadoStartup -Secret $password -Success
    $operatorPath = Join-Path $data 'operator.json'
    if ([IO.File]::ReadAllText($operatorPath).Contains($password)) { throw 'Plaintext operator password persisted.' }
    $original = (Get-FileHash -LiteralPath $operatorPath -Algorithm SHA256).Hash
    Test-YorikadoStartup -Secret $otherPassword
    if ((Get-FileHash -LiteralPath $operatorPath -Algorithm SHA256).Hash -ne $original) { throw 'Operator was overwritten.' }
    Write-Output 'PASS unconfigured start, short and mismatched secrets refused, setup saved no plaintext and refused replacement.'

    # Independent cookie jars for the desk and station, fresh connections after the hard stop.
    foreach ($pass in 1, 2) {
        $server = $http = $guestHttp = $null
        try {
            $server = Start-YorikadoServer
            $url = Wait-YorikadoListener $server
            $jar = [Net.CookieContainer]::new()
            $http = New-YorikadoClient $jar
            $guestHttp = New-YorikadoClient
            if ($pass -eq 1) {
                $checkpoint = Test-YorikadoVisit
                Write-Output 'PASS loopback, pages, guest denied issue/extend/end on both APIs, CSRF, login, origin, host, lifecycle, replay, conflict and logout revocation.'
            }
            else {
                Test-YorikadoRestart $checkpoint
                $loginToken = Get-YorikadoToken
                foreach ($i in 1..7) {
                    Invoke-YorikadoApi '/api/auth/login' @{ password = $otherPassword } -Token $loginToken -Expected 401
                }
                Invoke-YorikadoApi '/api/auth/login' @{ password = $otherPassword } -Token $loginToken -Expected 429
                Write-Output 'PASS login rate limit after eight requests.'
                Write-Output 'PASS restart revocation, re-login, unchanged visit and deadline, persisted replay and end.'
            }
        }
        finally {
            if ($http) { $http.Dispose() }
            if ($guestHttp) { $guestHttp.Dispose() }
            Stop-YorikadoServer $server
        }
    }
}
finally {
    if (([IO.File]::GetAttributes($data) -band [IO.FileAttributes]::ReparsePoint) -eq 0) {
        foreach ($name in 'operator.json', 'station-07.json', 'station-07.json.lock', 'station-07.json.tmp') {
            [IO.File]::Delete((Join-Path $data $name))
        }
        if ([IO.Directory]::GetFileSystemEntries($data).Length -eq 0) { [IO.Directory]::Delete($data, $false) }
    }
}

param(
    [string] $Dotnet = "dotnet",
    [switch] $Matrix,
    [string] $ReferenceKit
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.IO.Compression.FileSystem
$app = 'src/Yorikado/bin/Release/net10.0-windows/Yorikado.dll'
if (!(Test-Path -LiteralPath $app)) { throw "Build the Release configuration first." }

function Assert-YorikadoPixel($Frame, [int] $X, [int] $Y, [int] $Rgb, [string] $Region, [string] $Path) {
    $actual = $Frame.GetPixel($X, $Y)
    $expected = [Drawing.Color]::FromArgb($Rgb)
    if ($actual.A -ne 255 -or
        [Math]::Abs([int]$actual.R - $expected.R) -gt 4 -or
        [Math]::Abs([int]$actual.G - $expected.G) -gt 4 -or
        [Math]::Abs([int]$actual.B - $expected.B) -gt 4) {
        throw ("Unexpected {0} at {1},{2} in {3}. Expected #{4:X6}, got {5}" -f $Region, $X, $Y, $Path, $Rgb, $actual)
    }
}

function Export-YorikadoFrames([string] $Size, [int] $Dpi, [string] $Locale, [string] $Output) {
    & $Dotnet $app --visual-test --all --size $Size --dpi $Dpi --locale $Locale --output $Output
    if ($LASTEXITCODE) { throw "Export failed at $Size, $Dpi DPI" }
    $files = @(Get-ChildItem -LiteralPath $Output -Filter '*.png' -File)
    if ($files.Count -ne 7) { throw "Expected 7 images in $Output" }
    foreach ($file in $files) {
        $frame = [Drawing.Bitmap]::new($file.FullName)
        try {
            if ("$($frame.Width)x$($frame.Height)" -ne $Size) { throw "Unexpected size for $file" }
            if ($frame.GetPixel(5, 5).A -ne 255) { throw "Unpainted background in $file" }
            if ($file.Name -ne '01-login.png') {
                $scale = [Math]::Min($frame.Width / 1672, $frame.Height / 941)
                # The dock spans the window, including on ultrawide displays.
                $y = [int]($frame.Height - 40 * $scale)
                if ($file.Name -eq '07-extend.png') {
                    # The modal scrim (#AD08090A) darkens the dock underneath.
                    Assert-YorikadoPixel $frame 8 $y 0x0D0E0F 'dimmed dock' $file.FullName
                    # Sample the left inset of the centered dialog's primary button, away from text.
                    $buttonX = [int]($frame.Width / 2 - 280 * $scale)
                    $buttonY = [int]($frame.Height / 2 + 219 * $scale)
                    Assert-YorikadoPixel $frame $buttonX $buttonY 0xFF714D 'extension button' $file.FullName
                }
                else {
                    Assert-YorikadoPixel $frame 8 $y 0x17181B 'dock' $file.FullName
                }
            }
        }
        finally { $frame.Dispose() }
    }
    Write-Output "7 frames OK  $Size  $Dpi DPI  $Locale"
}

Export-YorikadoFrames '1672x941' 96 'ru-RU' 'artifacts/screens'
Export-YorikadoFrames '1672x941' 96 'en-US' 'artifacts/en'
if ($Matrix) {
    foreach ($size in @('1280x720','1920x1080','2560x1440','1440x1080','1280x960','2560x1080')) {
        foreach ($dpi in @(96,120,144)) {
            Export-YorikadoFrames $size $dpi 'ru-RU' "artifacts/matrix/$size-$dpi"
        }
    }
}

if (!$ReferenceKit) { return }
$archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $ReferenceKit))
try {
    $meta = $archive.Entries | Where-Object { $_.Name -like '*_layout.json' } | Select-Object -First 1
    $reader = [IO.StreamReader]::new($meta.Open())
    $layout = $reader.ReadToEnd() | ConvertFrom-Json
    $reader.Dispose()
    $output = (New-Item -ItemType Directory -Force 'artifacts/comparison').FullName
    foreach ($file in Get-ChildItem 'artifacts/screens' -Filter '*.png') {
        $info = $layout.screens.($file.BaseName)
        $entry = $archive.Entries | Where-Object { $_.FullName.EndsWith($info.reference) } | Select-Object -First 1
        $stream = $entry.Open()
        $sha = [Security.Cryptography.SHA256]::Create()
        $digest = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','')
        $sha.Dispose()
        $stream.Dispose()
        if ($digest -ne $info.sha256) { throw "Checksum mismatch in $entry" }
        $stream = $entry.Open()
        $reference = [Drawing.Image]::FromStream($stream)
        $actual = [Drawing.Image]::FromFile($file.FullName)
        $pair = [Drawing.Bitmap]::new(3344,941)
        $overlay = [Drawing.Bitmap]::new(1672,941)
        $g = [Drawing.Graphics]::FromImage($pair)
        $g.DrawImageUnscaled($reference,0,0)
        $g.DrawImageUnscaled($actual,1672,0)
        $g.Dispose()
        $pair.Save((Join-Path $output ("pair-" + $file.Name)),[Drawing.Imaging.ImageFormat]::Png)
        $g = [Drawing.Graphics]::FromImage($overlay)
        $g.DrawImageUnscaled($reference,0,0)
        $attrs = [Drawing.Imaging.ImageAttributes]::new()
        $alpha = [Drawing.Imaging.ColorMatrix]::new()
        $alpha.Matrix33 = 0.5
        $attrs.SetColorMatrix($alpha)
        $g.DrawImage($actual,[Drawing.Rectangle]::new(0,0,1672,941),0,0,1672,941,[Drawing.GraphicsUnit]::Pixel,$attrs)
        $g.Dispose()
        $overlay.Save((Join-Path $output ("overlay-" + $file.Name)),[Drawing.Imaging.ImageFormat]::Png)
        $attrs.Dispose()
        $pair.Dispose()
        $overlay.Dispose()
        $actual.Dispose()
        $reference.Dispose()
        $stream.Dispose()
        Write-Output "SHA-256 verified, pair and 50% overlay saved for $($file.Name)"
    }
}
finally { $archive.Dispose() }

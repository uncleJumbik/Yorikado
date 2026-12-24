# Windows PowerShell 5.1 can prepend a UTF-8 BOM before the first password
# when the runner uses code page 65001. StandardInput auto-flushes on creation.
function Start-YorikadoTestProcess([Diagnostics.ProcessStartInfo] $Info) {
    $utf8 = [Text.UTF8Encoding]::new($false)
    if ($Info.PSObject.Properties['StandardInputEncoding']) {
        $Info.StandardInputEncoding = $utf8
        return [Diagnostics.Process]::Start($Info)
    }

    # .NET Framework inherits Console.InputEncoding. Keep the same code page
    # and suppress its preamble only while constructing the redirected writer.
    $previous = [Console]::InputEncoding
    if ($previous.CodePage -ne $utf8.CodePage -or !$previous.GetPreamble().Length) {
        return [Diagnostics.Process]::Start($Info)
    }
    try {
        [Console]::InputEncoding = $utf8
        return [Diagnostics.Process]::Start($Info)
    }
    finally { [Console]::InputEncoding = $previous }
}

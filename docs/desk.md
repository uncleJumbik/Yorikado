# Two guest windows and one front desk

[Русская инструкция](DESK.txt) · [Back to the demo](../README.md#try-it)

Use a single Windows x64 computer and fictional data. Keep the two guest profiles and operator password private. The guest interface has an English option. The front desk labels below are in Russian.

## First run

Extract the entire Windows ZIP and close the offline demo. Open PowerShell in the folder containing `Yorikado Demo.exe`. Run each line separately and stop if a command fails. Save the folder path printed by `$data`. The first setup command prompts twice for a **new test password** of 12 to 128 characters. Typing is hidden.

```powershell
$data = Join-Path $env:LOCALAPPDATA ('Yorikado Lab ' + [guid]::NewGuid())
$data
.\Server\Yorikado.Server.exe --setup-operator --data-dir "$data"
.\Server\Yorikado.Server.exe --setup-stations --data-dir "$data"
```

## Start the lab

Use the same PowerShell window. Leave it open after the last command. The first two commands start separate guest windows. They may overlap. Use **Alt+Tab** to switch between them. They reconnect when the server starts.

```powershell
.\Client\Yorikado.exe --windowed --locale en-US --station 07 --station-profile "$data\profiles\station-07.json"
.\Client\Yorikado.exe --windowed --locale en-US --station 08 --station-profile "$data\profiles\station-08.json"
.\Server\Yorikado.Server.exe --data-dir "$data"
```

Open [127.0.0.1:5077](http://127.0.0.1:5077/) in a browser and sign in with your test password. If this port is already in use, add `--port 5080` to all three commands and open port 5080 instead. Keep other programs running.

## A two-minute check

| At the desk | What to look for |
| --- | --- |
| **Начать смену** → confirm | Start a shift. Close the report. |
| Select **07**, **30 мин**, then **Выдать код** | Enter the six-digit code in guest window 07 within five minutes. Each guest needs a new desk code. `070707` belongs to the standalone demo. |
| Select **08**, **1 час**, then **Выдать код** | Enter the second code in window 08. Both clocks are running. |
| Keep **08** selected, choose **30 мин**, then **Продлить** | Only 08 gains 30 minutes. The guest at 07 keeps the original deadline. |
| **Завершить смену** → confirm | At the initial rate of 180 ₽ per hour, two issues and an extension total 360 ₽. Closing the shift leaves both visits active. |
| Select each station, **Завершить сеанс** → confirm | End visits one at a time. Check that the selected window alone returns to sign-in. |

## Shut down or reconnect

Click **Выйти** to sign out of the desk. Close both guest windows with **Alt+F4** and press **Ctrl+C** in the server console. Closing a window does not stop a visit. Time continues while the server is offline.

For another run, open PowerShell in the bundle folder, type `$data = Read-Host 'Data folder'`, paste the saved path without quotes and repeat [Start the lab](#start-the-lab). Keep data separate from program files. [Offline backups](backup.md) are unencrypted and must stay private.

For a single seat on a new lab, set up only the operator. Run `.\Client\Yorikado.exe --station 07 --windowed --locale en-US` and start the server with the same data directory.

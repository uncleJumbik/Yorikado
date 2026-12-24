# Contributing to Yorikado

[English overview](README.md) · [Обзор по-русски](README.ru.md) · [Roadmap](docs/roadmap.md) · [Private reports](SECURITY.md)

Issues and pull requests are welcome in English or Russian. Можно писать по-русски.

A useful first contribution can be as small as a screenshot of a label that gets cut off at 125% scaling, a clearer translation or a test for a timer edge case. For a larger feature, describe the guest or operator workflow in an issue before writing code.

## Run the guest demo

For feedback on a packaged build, extract the complete ZIP and open **Yorikado Demo.exe**. For development, open PowerShell in the repository root on Windows x64 with the .NET 10 SDK.

```powershell
dotnet build Yorikado.slnx -c Release
dotnet run --no-build --project src/Yorikado -c Release -- --demo --windowed
```

Choose **By code** and enter `070707`. Switch languages with **RU** or **EN**. The offline demo simulates app launches. Use fictional data for every test and screenshot. Follow the [local lab guide](docs/DESK.txt) for a separate operator desk and guest windows.

## Find the right place

| Change | Start here | Check |
| --- | --- | --- |
| Guest screens and keyboard navigation | [WPF client](src/Yorikado) | Try Tab, Shift+Tab, Enter and Escape. Check focus after closing dialogs. |
| Guest text | [Language files](src/Yorikado/Assets) | Keep the same keys and placeholders such as `{0}` in each `en.*.json` and `ru.*.json` pair. |
| Balance, orders, clock and local launch rules | [Core](src/Yorikado.Core) | Add a regression case in [guest tests](tests/Yorikado.Tests). |
| Operator actions, station state and reports | [Server](src/Yorikado.Server) | Cover permission checks, repeated requests and restart behavior in [server tests](tests/Yorikado.Server.Tests). |
| Artwork and catalog | [Asset guide](docs/assets.md) | Record sources and redistribution terms. Keep private reference art and personal overrides out of the repository. |

## Verify a change

After rebuilding the solution, run the checks relevant to your change. The two test projects are console programs. A nonzero exit code indicates failure.

```powershell
.\.github\check-locales.ps1
dotnet run --no-build --project tests/Yorikado.Tests -c Release
dotnet run --no-build --project tests/Yorikado.Server.Tests -c Release
$app = 'src/Yorikado/bin/Release/net10.0-windows/Yorikado.dll'
dotnet $app --demo --smoke-test --locale ru-RU
dotnet $app --demo --smoke-test --locale en-US
```

For visual changes, export seven guest views in both languages and inspect the affected views in `artifacts/screens` and `artifacts/en`. The script checks image dimensions and samples parts of the layout. Use `-Matrix` for additional resolutions and DPI settings.

```powershell
powershell.exe -NoProfile -File .\tools\VisualChecks.ps1
```

The [Windows workflow](.github/workflows/windows.yml) also runs the [portable kit builder](tools/Build-StationWpf.ps1). The basic build exercises the unpacked client, loopback server and offline restore. Tests that require prior versions or an interactive desktop are separate. See [package verification](docs/portable-rc.md). CI leaves the builds and screenshots on its temporary runner.

## Open a pull request

Explain the observed behavior, your change and how a maintainer can reproduce it. List checks you ran, outcomes and remaining gaps. For UI work, include a cropped screenshot with language, resolution and Windows scaling.

Keep generated files under `artifacts/`. Review the diff and attachments for guest data, private files and paths. Keep passwords, cookies, station profiles, local executable mappings and backups private. Use [the security reporting process](SECURITY.md) for a suspected vulnerability.

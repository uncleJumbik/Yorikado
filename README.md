<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/wordmark-dark.svg">
    <img src="docs/wordmark.svg" width="284" alt="Yorikado">
  </picture>
</p>
<p align="center"><strong>A Windows launcher and front desk for gaming cafés.</strong><br>
Run a guest session from the first game to the last minute, all on one PC.</p>

<p align="center">
  <a href="https://github.com/uncleJumbik/Yorikado/releases/download/v0.6.7-preview.1/Yorikado-0.6.7-preview.1-win-x64.zip"><strong>Download for Windows</strong></a> &nbsp;·&nbsp;
  <a href="https://github.com/uncleJumbik/Yorikado/releases/download/v0.6.7-preview.1/Yorikado-Preview.mp4">Watch 20s demo</a> &nbsp;·&nbsp;
  <a href="#at-the-desk">Front desk</a> &nbsp;·&nbsp;
  <a href="#make-it-yours">Customize</a> &nbsp;·&nbsp;
  <a href="docs/roadmap.md">Roadmap</a> &nbsp;·&nbsp;
  <a href="README.ru.md">По-русски</a>
</p>

[![Yorikado on PC 07. The Kirisame poster, six recent games and a live session dock.](docs/screens/guest-home-en.png)](docs/screens/guest-home-en.png)

<p align="center"><strong>Preview 1</strong> &nbsp; / &nbsp; Windows x64 &nbsp; / &nbsp; WPF + .NET 10 &nbsp; / &nbsp; English &amp; Russian</p>

## Try it

1. Download the [Windows x64 ZIP](https://github.com/uncleJumbik/Yorikado/releases/download/v0.6.7-preview.1/Yorikado-0.6.7-preview.1-win-x64.zip) (128 MB). Extract the **whole** archive to a new folder.
2. Double-click **`Yorikado Demo.exe`**. You're already signed in at **PC 07**.

The demo runs offline with its own .NET runtime. Games and apps show a simulated launch. Close the window to reset the demo. To see the sign-in screen, sign out, select **By code** and enter **`070707`**. The language switch sits below the sign-in form.

[Release notes and checksums](https://github.com/uncleJumbik/Yorikado/releases/tag/v0.6.7-preview.1)

**Working from source?** Open PowerShell in the repository root on Windows with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet run --project src/Yorikado -c Release -- --demo --windowed --quick-start --locale en-US
```

## Take a tour

| Find a game | Order at the bar |
| :--- | :--- |
| [![Library with game covers and filters](docs/screens/guest-library-en.png)](docs/screens/guest-library-en.png) | [![A cola and cheeseburger in the cart](docs/screens/guest-bar-en.png)](docs/screens/guest-bar-en.png) |
| Press **Ctrl+F**, type **Breach**, then press **Enter**. Try the heart on a cover to save a favorite. | A cola and cheeseburger cost 370 ₽. Buy both, then add an hour for 180 ₽. Your starting 850 ₽ becomes **300 ₽**. |

<details>
<summary><strong>See sign-in, profile, PC settings and extra time</strong></summary>

| Sign in | Change the profile cover |
| --- | --- |
| [![Guest sign-in](docs/screens/login.jpg)](docs/screens/login.jpg) | [![Guest profile](docs/screens/guest-profile-en.png)](docs/screens/guest-profile-en.png) |
| **Preview settings** | **Extend a visit** |
| [![PC settings](docs/screens/guest-settings-en.png)](docs/screens/guest-settings-en.png) | [![Time offers](docs/screens/guest-extend-en.png)](docs/screens/guest-extend-en.png) |

**F11** toggles fullscreen. **Esc** goes back. **Alt+F4** closes the window. Turn off motion in **PC settings → Interface → Animations**.

</details>

## At the desk

Open [the two-station guide](docs/desk.md) to try the other side of a visit. One operator in a browser manages two independent Windows clients. The desk UI is in Russian. The guide includes translations.

| Station 08 after an extension | Closed shift with both visits still running |
| --- | --- |
| [![Operator desk showing station 08 and its history](docs/screens/desk-08-active.png)](docs/screens/desk-08-active.png) | [![Shift report for stations 07 and 08](docs/screens/desk-shift-closed.png)](docs/screens/desk-shift-closed.png) |

Give **07** half an hour and **08** an hour. Extend only **08** by 30 minutes. Close the shift and check **3 operations · 120 minutes · 360 ₽**. Both guests keep playing. Restart the server and each window reconnects with its original deadline.

> **Preview scope**  
> One Windows PC, loopback only, fictional visits and test prices. No payments, Windows lockdown or LAN deployment. The standalone bar simulates orders. Connected guests can only open [locally approved apps](docs/applications.md) during a live visit. The list starts empty.

[Five-station rehearsal](docs/rehearsal.md) · [Test pricing](docs/pricing.md) · [Shift reports](docs/shifts.md) · [Backup and restore](docs/backup.md)

## Make it yours

Start a fork by changing one cover. Copy [the catalog](src/Yorikado/Assets/catalog.json) to `Client/overrides/catalog.json` beside the packaged client. Keep the game IDs, replace `Client/overrides/art/hero.png` with your panorama and open `Client/Yorikado.exe` directly. The one-click demo always uses its bundled artwork.

[Artwork sizes and sources](docs/assets.md) · [Game catalog](src/Yorikado/Assets) · [Session rules](src/Yorikado.Core) · [Operator server](src/Yorikado.Server)

## Contribute

A screenshot of a clipped label, a more natural translation or a failing test for an edge case are good first contributions. English and Russian are both welcome.

[Contributor guide](CONTRIBUTING.md) · [Report a security issue privately](SECURITY.md) · [Release notes](CHANGELOG.md)

Code is covered by the [MIT license](LICENSE). See [third-party notices](docs/THIRD-PARTY.txt) for Manrope, .NET and artwork credits.

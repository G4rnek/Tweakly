<p align="center">
  <img src="banner.png" alt="Tweakly" width="100%">
</p>

<p align="center">
  <a href="https://github.com/G4rnek/Tweakly/releases/latest/download/Tweakly.exe">
    <img src="download-button.png" alt="Download Tweakly.exe" width="280">
  </a>
</p>

A Windows optimizer with one-click help, cleanup, tweaks, an app installer, an uninstaller, drive health and repair tools.
Built with C# (.NET 9, WPF) and WebView2. No Electron.

64-bit Windows 10 and 11. No .NET installation needed.
If Windows SmartScreen appears, click **More info → Run anyway**. The app is not code-signed yet.

**[Polski opis poniżej](#-po-polsku)**

## Features

| Tab | What it does |
|---|---|
| **Dashboard** | One button that cleans temporary files, flushes DNS, optimizes drives and restarts Explorer, a PC health score and temperatures |
| **Easy mode** | Three levels (Light, Boost, Maximum) applied with one button, with undo for settings |
| **Cleanup** | Temporary files, caches, logs and Recycle Bin, with a size scan first |
| **Performance** | Game, system, Explorer and taskbar tweaks |
| **Privacy** | Telemetry, ads, suggestions and app telemetry switches |
| **Services** | Disable services you do not need; the previous start type is remembered |
| **Startup** | Registry entries, startup folder, logon tasks and Store apps |
| **Install apps** | Browsers, game launchers, messengers and tools installed through `winget` |
| **Uninstaller** | Runs the original uninstaller, then finds leftovers for you to review |
| **Updates** | App updates through `winget` |
| **Drives** | Temperature, power-on hours, wear and data written (TBW) |
| **Network** | Internet speed test (Cloudflare servers), ping test, DNS presets, network reset |
| **Windows repair** | SFC, DISM and CHKDSK |
| **Restore** | Create, list and delete system restore points, daily or weekly automatic points |

Every cleanup category and tweak has a risk label: green (safe), yellow (caution) or red (risky).
Dark and light theme, English and Polish, collapsible menu groups.
At startup Tweakly asks GitHub whether a newer release exists and tells you. When there is one, an **Update** button appears in the title bar: one click downloads it, verifies its SHA-256 checksum, replaces the app and restarts it. Nothing is installed without that click.

## Requirements

- 64-bit Windows 10 or 11
- Administrator rights
- [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) (built into Windows 11)
- Optional: [PawnIO](https://pawnio.eu/) driver for CPU temperature (the app can install it for you)
- Optional: `winget` for the Install apps and Updates tabs

Some readings and tweaks depend on your hardware and Windows edition.

## ⚠️ Warning

Tweakly changes the registry, services, power and network settings, and can permanently delete files.
Create a system restore point first and read each description before switching something on. Use at your own risk.

## Build

Requires the .NET 9 SDK. Run in the project folder:

```powershell
dotnet publish -c Release -o publish
```

## Credits

- Inspired by [hellzerg/optimizer](https://github.com/hellzerg/optimizer)
- Temperature and drive sensors: [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)

## License

**All rights reserved.** You may view the code and run unmodified copies for personal use. Modifying, redistributing or selling it is not allowed without permission. See [LICENSE](LICENSE) and [third-party notices](THIRD-PARTY-NOTICES.md).

---

## 🇵🇱 Po polsku

Optymalizator Windows: szybka pomoc jednym przyciskiem, czyszczenie, ustawienia, pobieranie i odinstalowywanie programów, stan dysków i naprawa systemu.

- **Pulpit** – jeden przycisk: czyszczenie, DNS, optymalizacja dysków i restart Eksploratora, do tego wynik zdrowia komputera i temperatury
- **Łatwa optymalizacja** – poziomy Lekki, Mocny i Maksymalny z cofaniem ustawień
- **Czyszczenie, Wydajność, Prywatność, Usługi** – z kolorami ryzyka (zielony, żółty, czerwony)
- **Autostart, Pobieranie aplikacji, Odinstalowywanie, Aktualizacje**
- **Dyski** – temperatura, godziny pracy, zużycie i TBW
- **Sieć, Naprawa Windows, Punkty przywracania**
- Motyw ciemny i jasny, polski i angielski

Działa na 64-bitowym Windows 10 i 11 bez instalowania .NET. Wymaga uprawnień administratora. Temperatura procesora wymaga sterownika PawnIO.

**Uwaga:** aplikacja zmienia ustawienia systemu i może trwale usuwać pliki. Przed zmianami utwórz punkt przywracania.

<p align="center">
  <img src="banner.png" alt="Tweakly" width="100%">
</p>

<p align="center">
  <a href="https://github.com/G4rnek/Tweakly/releases/latest/download/Tweakly.exe">
    <img src="download-button.png" alt="Download Tweakly.exe" width="280">
  </a>
</p>

A Windows optimizer with one-click help, cleanup, tweaks, an uninstaller and repair tools.
Built with C# (.NET 9, WPF) and WebView2. No Electron.

64-bit Windows 10 and 11. No .NET installation needed.
If Windows SmartScreen appears, click **More info → Run anyway**. The app is not code-signed yet.

**[Polski opis poniżej](#-po-polsku)**

## Features

| Tab | What it does |
|---|---|
| **Dashboard** | One button that cleans temporary files, flushes DNS, optimizes drives and restarts Explorer; temperatures below. |
| **Easy mode** | One button that runs a set of cautious optimization steps, with undo for settings |
| **Cleanup** | Temporary files, caches, logs and Recycle Bin, with a size scan first |
| **Performance** | Game, system, Explorer and taskbar tweaks |
| **Privacy** | Telemetry, ads, suggestions and data collection switches |
| **Services** | Disable services you do not need; the previous start type is remembered |
| **Startup** | Registry entries, startup folder, logon tasks and Store apps |
| **Install apps** | Browsers, game launchers, messengers and tools installed through `winget` |
| **Uninstaller** | Runs the original uninstaller, then finds leftovers for you to review |
| **Drives** | Drive health and a largest-folders analysis |
| **Updates** | App updates through `winget` |
| **Network tools** | Ping test, DNS presets, network reset |
| **Windows repair** | SFC, DISM and CHKDSK |
| **Restore points** | Create, list and delete system restore points |

Every cleanup category and tweak has a risk label: green (safe), yellow (caution) or red (risky).
Also: collapsible menu groups, settings search (Ctrl+K), dark and light theme, English and Polish.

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
- Temperature readings: [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor)

## License

**All rights reserved.** You may view the code and run unmodified copies for personal use. Modifying, redistributing or selling it is not allowed without permission. See [LICENSE](LICENSE) and [third-party notices](THIRD-PARTY-NOTICES.md).

---

## 🇵🇱 Po polsku

Optymalizator Windows: szybka pomoc jednym przyciskiem, temperatury, czyszczenie, ustawienia, odinstalowywanie i naprawa systemu.

- **Łatwa optymalizacja** – jeden przycisk z ostrożnymi krokami i cofaniem ustawień
- **Czyszczenie, Wydajność, Prywatność, Usługi, Autostart**
- **Pobieranie aplikacji** przez winget i **Odinstalowywanie** z szukaniem pozostałości
- Kolory ryzyka przy ustawieniach: zielony, żółty i czerwony
- **Dyski, Aktualizacje, Narzędzia sieciowe, Naprawa Windows, Punkty przywracania**
- Wyszukiwarka ustawień (Ctrl+K), motyw ciemny i jasny, polski i angielski

Działa na 64-bitowym Windows 10 i 11 bez instalowania .NET. Wymaga uprawnień administratora.

**Uwaga:** aplikacja zmienia ustawienia systemu i może trwale usuwać pliki. Przed zmianami utwórz punkt przywracania.

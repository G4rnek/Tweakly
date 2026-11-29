using System.Diagnostics;
using Microsoft.Win32;

namespace Tweakly;

static class Sys
{
    static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>
    /// Pełna ścieżka narzędzia systemowego. Sama nazwa byłaby szukana najpierw w folderze aplikacji,
    /// więc podłożony tam plik uruchomiłby się z prawami administratora.
    /// </summary>
    public static string Full(string file)
    {
        if (Path.IsPathFullyQualified(file)) return file;
        if (!Path.HasExtension(file)) file += ".exe";
        var system = Environment.SystemDirectory;
        switch (file.ToLowerInvariant())
        {
            case "powershell.exe": return Path.Combine(system, "WindowsPowerShell", "v1.0", file);
            case "explorer.exe": return Path.Combine(Windows, file);
            case "winget.exe":
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", file);
        }
        var inSystem = Path.GetFullPath(Path.Combine(system, file));
        return File.Exists(inSystem) ? inSystem : Path.GetFullPath(Path.Combine(Windows, file));
    }

    /// <summary>Ustawienia wspólne dla uruchamianych narzędzi.</summary>
    public static ProcessStartInfo Harden(ProcessStartInfo psi)
    {
        psi.WorkingDirectory = Environment.SystemDirectory;
        // PowerShell nie może doładowywać modułów z folderów zapisywalnych bez praw administratora
        if (psi.FileName.EndsWith("powershell.exe", StringComparison.OrdinalIgnoreCase))
            psi.Environment["PSModulePath"] = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "Modules") + ";" +
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsPowerShell", "Modules");
        return psi;
    }

    public static (int Code, string Out) Run(string file, string args, int timeoutMs = 120_000)
    {
        var psi = new ProcessStartInfo(Full(file), args)
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(Harden(psi))!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return (-1, "Przekroczono czas"); }
        return (p.ExitCode, (outTask.Result + errTask.Result).Trim());
    }
}

public sealed class Tweak
{
    public required string Id, Group, Name, Desc;
    public bool Restart;
    public required Func<bool> Get;
    public required Action<bool> Set;
}

public record RegVal(RegistryKey Root, string Path, string Name, object On, object? Off, RegistryValueKind Kind = RegistryValueKind.DWord);

public static class Tweaks
{
    static readonly RegistryKey CU = Registry.CurrentUser, LM = Registry.LocalMachine;
    const string HighPerf = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    static Tweak Reg(string id, string group, string name, string desc, bool restart, params RegVal[] vals) => new()
    {
        Id = id, Group = group, Name = name, Desc = desc, Restart = restart,
        Get = () => vals.All(v =>
        {
            using var k = v.Root.OpenSubKey(v.Path);
            return k?.GetValue(v.Name)?.ToString() == v.On.ToString();
        }),
        Set = on =>
        {
            foreach (var v in vals)
            {
                using var k = v.Root.CreateSubKey(v.Path, true);
                if (on) k.SetValue(v.Name, v.On, v.Kind);
                else if (v.Off == null) k.DeleteValue(v.Name, false);
                else k.SetValue(v.Name, v.Off, v.Kind);
            }
        }
    };

    static RegVal D(RegistryKey r, string p, string n, int on, int? off) => new(r, p, n, on, off);
    static RegVal Sz(RegistryKey r, string p, string n, string on, string? off) => new(r, p, n, on, off, RegistryValueKind.String);

    const string CDM = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    const string ClassicMenu = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
    const string ADV = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    // (nazwa usługi, opis, domyślny typ startu)
    static readonly (string Svc, string Name, string Desc, string Def)[] Services =
    [
        ("DiagTrack", "Telemetria (Connected User Experiences)", "Wysyła dane diagnostyczne do Microsoftu", "auto"),
        ("dmwappushservice", "Routing komunikatów WAP", "Pomocnicza usługa telemetrii", "demand"),
        ("SysMain", "SysMain (Superfetch)", "Wstępnie ładuje programy do RAM. Na dyskach SSD zwykle zbędna", "auto"),
        ("WSearch", "Indeksowanie wyszukiwania", "Przyspiesza wyszukiwanie plików kosztem pracy dysku", "delayed-auto"),
        ("XblAuthManager", "Xbox Live — uwierzytelnianie", "Potrzebne tylko do gier z Xbox Live", "demand"),
        ("XblGameSave", "Xbox Live — zapisy gier", "Synchronizacja zapisów gier w chmurze Xbox", "demand"),
        ("XboxNetApiSvc", "Xbox Live — sieć", "Usługa sieciowa Xbox Live", "demand"),
        ("XboxGipSvc", "Akcesoria Xbox", "Obsługa akcesoriów Xbox (nie wyłączaj przy padzie Xbox)", "demand"),
        ("MapsBroker", "Mapy offline", "Pobieranie map do aplikacji Mapy", "auto"),
        ("lfsvc", "Geolokalizacja", "Udostępnia lokalizację aplikacjom", "demand"),
        ("RetailDemo", "Tryb demo sklepu", "Tryb pokazowy dla sklepów", "demand"),
        ("Fax", "Faks", "Wysyłanie i odbiór faksów", "demand"),
        ("Spooler", "Bufor wydruku", "Wyłącz tylko jeśli nie używasz drukarki", "auto"),
        ("RemoteRegistry", "Rejestr zdalny", "Zdalna edycja rejestru — dla bezpieczeństwa lepiej wyłączona", "demand"),
        ("WerSvc", "Raportowanie błędów", "Wysyłanie raportów o awariach", "demand"),
        ("TrkWks", "Śledzenie łączy", "Aktualizuje skróty po przeniesieniu plików w sieci", "auto"),
        ("PcaSvc", "Asystent zgodności programów", "Podpowiada ustawienia zgodności dla starych programów", "demand"),
        ("WMPNetworkSvc", "Udostępnianie Windows Media Player", "Udostępnia multimedia w sieci domowej", "demand"),
        ("wisvc", "Windows Insider", "Potrzebne tylko w programie testów Windows", "demand"),
        ("WalletService", "Portfel", "Obsługa portfela w systemie", "demand"),
        ("WpcMonSvc", "Kontrola rodzicielska", "Wyłącz tylko jeśli nie używasz kont dziecięcych", "demand"),
        ("SEMgrSvc", "Płatności i NFC", "Płatności zbliżeniowe, rzadko potrzebne na komputerze", "demand"),
        ("SCardSvr", "Karty inteligentne", "Wyłącz tylko jeśli nie używasz czytnika kart", "demand"),
        ("stisvc", "Skanery i aparaty", "Wyłącz tylko jeśli nie używasz skanera", "demand"),
        ("WbioSrvc", "Biometria", "Wyłączenie blokuje logowanie odciskiem i twarzą", "demand"),
        ("SensrSvc", "Monitorowanie czujników", "Automatyczna jasność na laptopach i tabletach", "demand"),
        ("AssignedAccessManagerSvc", "Tryb kiosku", "Używany tylko w trybie jednej aplikacji", "demand"),
        ("diagsvc", "Diagnostyka systemu", "Narzędzia rozwiązywania problemów", "demand"),
        ("diagnosticshub.standardcollector.service", "Zbieranie danych diagnostycznych", "Usługa narzędzi programistycznych", "demand"),
        ("SSDPSRV", "Wykrywanie urządzeń w sieci", "Wyłączenie ukryje urządzenia UPnP i DLNA", "demand"),
        ("TermService", "Pulpit zdalny", "Wyłącz jeśli nikt nie łączy się zdalnie z tym komputerem", "demand"),
        ("NvTelemetryContainer", "Telemetria NVIDIA", "Zbiera dane o użyciu sterowników NVIDIA", "auto"),
        ("PhoneSvc", "Telefonia", "Obsługa telefonii w aplikacjach", "demand"),
    ];

    static Tweak Svc((string Svc, string Name, string Desc, string Def) s) => new()
    {
        Id = "svc_" + s.Svc, Group = "services", Name = s.Name, Desc = s.Desc + $"  ·  {s.Svc}",
        Get = () =>
        {
            using var k = LM.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + s.Svc);
            return k?.GetValue("Start") is int v && v == 4;
        },
        Set = on =>
        {
            const string backup = @"SOFTWARE\Tweakly\ServiceBackup";
            if (on)
            {
                using (var cur = LM.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + s.Svc))
                    if (cur?.GetValue("Start") is int start && start is 2 or 3)
                    {
                        var type = start == 3 ? "demand" : cur.GetValue("DelayedAutostart") is int d && d == 1 ? "delayed-auto" : "auto";
                        using var b = LM.CreateSubKey(backup, true);
                        b.SetValue(s.Svc, type);
                    }
                Sys.Run("sc.exe", $"config {s.Svc} start= disabled");
                Sys.Run("sc.exe", $"stop {s.Svc}", 15000);
            }
            else
            {
                string def = s.Def;
                // drugi klucz to kopie zapisane przed zmianą nazwy aplikacji
                foreach (var path in new[] { @"SOFTWARE\Iskra\ServiceBackup", @"SOFTWARE\Voltix\ServiceBackup", backup })
                    using (var b = LM.OpenSubKey(path))
                        if (b?.GetValue(s.Svc) is "auto" or "demand" or "delayed-auto") def = (string)b.GetValue(s.Svc)!;
                Sys.Run("sc.exe", $"config {s.Svc} start= {def}");
                if (def != "demand") Sys.Run("sc.exe", $"start {s.Svc}", 15000);
            }
        }
    };

    static readonly List<Tweak> All = Build();

    static List<Tweak> Build()
    {
        var l = new List<Tweak>
        {
            // ── Wydajność ──
            new()
            {
                Id = "powerplan", Group = "perf", Name = "Plan zasilania: Wysoka wydajność",
                Desc = "Procesor nie obniża taktowania tak agresywnie. Wyłączenie przywraca plan Zrównoważony",
                Get = () => Sys.Run("powercfg", "/getactivescheme", 10000).Out.Contains(HighPerf, StringComparison.OrdinalIgnoreCase),
                Set = on =>
                {
                    if (on && Sys.Run("powercfg", "/setactive SCHEME_MIN").Code != 0)
                    {
                        Sys.Run("powercfg", $"-duplicatescheme {HighPerf} {HighPerf}");
                        Sys.Run("powercfg", "/setactive SCHEME_MIN");
                    }
                    else if (!on) Sys.Run("powercfg", "/setactive SCHEME_BALANCED");
                }
            },
            Reg("gamemode", "perf", "Tryb gry", "Windows priorytetyzuje grę i wstrzymuje aktualizacje w tle", false,
                D(CU, @"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1, 0), D(CU, @"Software\Microsoft\GameBar", "AllowAutoGameMode", 1, 0)),
            Reg("hags", "perf", "Sprzętowe planowanie GPU", "Karta graficzna sama zarządza pamięcią — mniejsze opóźnienia (GTX 10xx / RX 5000 i nowsze)", true,
                D(LM, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2, 1)),
            Reg("gamedvr", "perf", "Wyłącz nagrywanie w tle (Game DVR)", "Xbox Game Bar nie nagrywa gry w tle — więcej FPS", false,
                D(CU, @"System\GameConfigStore", "GameDVR_Enabled", 0, 1), D(LM, @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0, null)),
            Reg("visualfx", "perf", "Efekty wizualne: najlepsza wydajność", "Wyłącza animacje okien, cienie i wygładzanie przejść systemu", true,
                D(CU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting", 2, 0)),
            Reg("transparency", "perf", "Wyłącz przezroczystość", "Pasek zadań i menu Start bez efektu szkła", false,
                D(CU, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0, 1)),
            Reg("menudelay", "perf", "Szybsze menu", "Menu kontekstowe otwierają się natychmiast (bez 400 ms opóźnienia)", true,
                Sz(CU, @"Control Panel\Desktop", "MenuShowDelay", "0", "400")),
            Reg("mouseaccel", "perf", "Wyłącz akcelerację myszy", "Ruch kursora 1:1 — przydatne w grach", false,
                Sz(CU, @"Control Panel\Mouse", "MouseSpeed", "0", "1"), Sz(CU, @"Control Panel\Mouse", "MouseThreshold1", "0", "6"), Sz(CU, @"Control Panel\Mouse", "MouseThreshold2", "0", "10")),
            Reg("netthrottle", "perf", "Bez ograniczania sieci", "Wyłącza dławienie ruchu sieciowego przy odtwarzaniu multimediów", true,
                D(LM, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), 10),
                D(LM, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile", "SystemResponsiveness", 0, 20)),
            Reg("bgapps", "perf", "Zablokuj aplikacje w tle", "Aplikacje ze Sklepu nie działają w tle", false,
                D(CU, @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications", "GlobalUserDisabled", 1, 0)),
            new()
            {
                Id = "hibernate", Group = "perf", Name = "Wyłącz hibernację",
                Desc = "Usuwa plik hiberfil.sys (zwalnia kilka GB). Wyłącza też szybkie uruchamianie",
                Get = () => { using var k = LM.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power"); return k?.GetValue("HibernateEnabled") is int v && v == 0; },
                Set = on => Sys.Run("powercfg", on ? "/h off" : "/h on")
            },

            // ── Prywatność ──
            Reg("telemetry", "privacy", "Wyłącz telemetrię", "Minimalny poziom danych diagnostycznych wysyłanych do Microsoftu", false,
                D(LM, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0, null),
                D(LM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "AllowTelemetry", 0, null)),
            Reg("adid", "privacy", "Wyłącz identyfikator reklamowy", "Aplikacje nie dostaną Twojego ID do personalizacji reklam", false,
                D(CU, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, 1)),
            Reg("tailored", "privacy", "Wyłącz dopasowane środowisko", "Microsoft nie używa danych diagnostycznych do porad i reklam", false,
                D(CU, @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, 1)),
            Reg("activity", "privacy", "Wyłącz historię aktywności", "Windows nie zbiera listy otwieranych plików i stron", false,
                D(LM, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0, null),
                D(LM, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", 0, null)),
            Reg("suggestions", "privacy", "Wyłącz sugestie i reklamy w systemie", "Bez polecanych aplikacji w menu Start i porad na ekranie blokady", false,
                D(CU, CDM, "SystemPaneSuggestionsEnabled", 0, 1), D(CU, CDM, "SubscribedContent-338388Enabled", 0, 1),
                D(CU, CDM, "SubscribedContent-338389Enabled", 0, 1), D(CU, CDM, "SubscribedContent-353694Enabled", 0, 1),
                D(CU, CDM, "SilentInstalledAppsEnabled", 0, 1), D(CU, CDM, "RotatingLockScreenOverlayEnabled", 0, 1)),
            Reg("startrecs", "privacy", "Ukryj polecane w menu Start", "Wyłącza sekcję z kontami i promocjami w menu Start", false,
                D(CU, ADV, "Start_IrisRecommendations", 0, 1), D(CU, ADV, "Start_AccountNotifications", 0, 1)),
            Reg("bing", "privacy", "Wyłącz Bing w wyszukiwarce Start", "Wyszukiwanie w menu Start tylko lokalnie", true,
                D(CU, @"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0, null),
                D(CU, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1, null)),
            Reg("copilot", "privacy", "Wyłącz Copilot", "Ukrywa asystenta Copilot w systemie", true,
                D(CU, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", 1, null)),
            Reg("recall", "privacy", "Wyłącz Recall", "Zablokuj zapisywanie zrzutów ekranu przez funkcję Recall", true,
                D(LM, @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI", "DisableAIDataAnalysis", 1, null)),
            Reg("feedback", "privacy", "Nie pytaj o opinie", "Windows nie wyświetla próśb o ocenę", false,
                D(CU, @"Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0, null)),
            Reg("location", "privacy", "Wyłącz dostęp do lokalizacji", "Aplikacje nie mogą odczytać Twojej lokalizacji", false,
                Sz(LM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\location", "Value", "Deny", "Allow")),
            // ── Wydajność: dodatkowe ──
            Reg("startupdelay", "perf", "Szybszy autostart", "Usuwa sztuczne opóźnienie programów startujących z Windows", true,
                D(CU, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec", 0, null)),
            Reg("powerthrottle", "perf", "Wyłącz dławienie energii", "Programy w tle nie są spowalniane. Większe zużycie prądu", true,
                D(LM, @"SYSTEM\CurrentControlSet\Control\Power\PowerThrottling", "PowerThrottlingOff", 1, null)),
            Reg("fastboot", "perf", "Wyłącz szybkie uruchamianie", "Pełny restart sterowników przy każdym włączeniu. Start może być wolniejszy", true,
                D(LM, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", 0, 1)),
            Reg("autoendtasks", "perf", "Szybsze zamykanie systemu", "Zawieszone programy są zamykane automatycznie. Niezapisane dane mogą przepaść", true,
                Sz(CU, @"Control Panel\Desktop", "AutoEndTasks", "1", null), Sz(CU, @"Control Panel\Desktop", "WaitToKillAppTimeout", "2000", null)),
            Reg("minanimate", "perf", "Wyłącz animacje okien", "Okna minimalizują się natychmiast", true,
                Sz(CU, @"Control Panel\Desktop\WindowMetrics", "MinAnimate", "0", "1")),
            Reg("tbanim", "perf", "Wyłącz animacje paska zadań", "Mniej efektów na pasku zadań", true, D(CU, ADV, "TaskbarAnimations", 0, 1)),
            Reg("delivery", "perf", "Nie udostępniaj aktualizacji innym", "Windows nie wysyła pobranych aktualizacji do innych komputerów", false,
                D(LM, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", 0, null)),
            Reg("edgeboost", "perf", "Edge nie działa w tle", "Wyłącza przyspieszony start i tryb w tle przeglądarki Edge", false,
                D(LM, @"SOFTWARE\Policies\Microsoft\Edge", "StartupBoostEnabled", 0, null), D(LM, @"SOFTWARE\Policies\Microsoft\Edge", "BackgroundModeEnabled", 0, null)),
            Reg("widgets", "perf", "Wyłącz widżety", "Usuwa panel widżetów i wiadomości", true,
                D(LM, @"SOFTWARE\Policies\Microsoft\Dsh", "AllowNewsAndInterests", 0, null)),
            Reg("fileext", "perf", "Pokazuj rozszerzenia plików", "Łatwiej rozpoznać podejrzane pliki", true, D(CU, ADV, "HideFileExt", 0, 1)),
            Reg("hidden", "perf", "Pokazuj ukryte pliki", "Eksplorator wyświetla ukryte pliki i foldery", true, D(CU, ADV, "Hidden", 1, 2)),
            Reg("thispc", "perf", "Eksplorator otwiera „Ten komputer”", "Zamiast strony głównej z ostatnimi plikami", false, D(CU, ADV, "LaunchTo", 1, 2)),
            Reg("endtask", "perf", "„Zakończ zadanie” na pasku zadań", "Zamykanie zawieszonych programów prawym przyciskiem (Windows 11)", false,
                D(CU, ADV + @"\TaskbarDeveloperSettings", "TaskbarEndTask", 1, 0)),
            new()
            {
                Id = "classicmenu", Group = "perf", Name = "Klasyczne menu kontekstowe", Restart = true,
                Desc = "Pełne menu pod prawym przyciskiem jak w Windows 10",
                Get = () => { using var k = CU.OpenSubKey(ClassicMenu + @"\InprocServer32"); return k?.GetValue("") is ""; },
                Set = on =>
                {
                    if (on) { using var k = CU.CreateSubKey(ClassicMenu + @"\InprocServer32", true); k.SetValue("", ""); }
                    else CU.DeleteSubKeyTree(ClassicMenu, false);
                }
            },

            // ── Prywatność: dodatkowe ──
            Reg("typing", "privacy", "Nie zbieraj danych o pisaniu", "Windows nie uczy się z tego, co piszesz i rysujesz", false,
                D(CU, @"Software\Microsoft\InputPersonalization", "RestrictImplicitTextCollection", 1, 0), D(CU, @"Software\Microsoft\InputPersonalization", "RestrictImplicitInkCollection", 1, 0)),
            Reg("speech", "privacy", "Wyłącz rozpoznawanie mowy online", "Nagrania głosu nie trafiają do Microsoftu", false,
                D(CU, @"Software\Microsoft\Speech_OneCore\Settings\OnlineSpeechPrivacy", "HasAccepted", 0, null)),
            Reg("apptrack", "privacy", "Nie śledź uruchamianych programów", "Menu Start nie zapamiętuje, czego używasz", false, D(CU, ADV, "Start_TrackProgs", 0, 1)),
            Reg("langlist", "privacy", "Nie udostępniaj listy języków stronom", "Strony nie odczytają Twojej listy języków z systemu", false,
                D(CU, @"Control Panel\International\User Profile", "HttpAcceptLanguageOptOut", 1, 0)),
            Reg("clipcloud", "privacy", "Wyłącz schowek w chmurze", "Skopiowane treści nie są przesyłane między urządzeniami", false,
                D(LM, @"SOFTWARE\Policies\Microsoft\Windows\System", "AllowCrossDeviceClipboard", 0, null)),
            Reg("edgedata", "privacy", "Ogranicz dane z Edge", "Przeglądarka Edge nie wysyła danych diagnostycznych i reklamowych", false,
                D(LM, @"SOFTWARE\Policies\Microsoft\Edge", "DiagnosticData", 0, null), D(LM, @"SOFTWARE\Policies\Microsoft\Edge", "PersonalizationReportingEnabled", 0, null)),
            Reg("tips", "privacy", "Wyłącz porady Windows", "Bez wyskakujących wskazówek podczas pracy", false,
                D(CU, CDM, "SoftLandingEnabled", 0, 1), D(CU, CDM, "SubscribedContent-310093Enabled", 0, 1)),
            Reg("consumer", "privacy", "Nie instaluj polecanych aplikacji", "Blokuje automatyczne dodawanie aplikacji (głównie Enterprise i Education)", false,
                D(LM, @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableWindowsConsumerFeatures", 1, null)),
            Reg("highlights", "privacy", "Wyłącz wyróżnienia w wyszukiwaniu", "Pole wyszukiwania bez grafik i wiadomości", false,
                D(CU, @"Software\Microsoft\Windows\CurrentVersion\SearchSettings", "IsDynamicSearchBoxEnabled", 0, 1)),
            Reg("cortana", "privacy", "Wyłącz Cortanę", "Dotyczy starszych wersji Windows", true,
                D(LM, @"SOFTWARE\Policies\Microsoft\Windows\Windows Search", "AllowCortana", 0, null)),
            // ── pasek zadań, system i telemetria programów ──
            Reg("tbsearch", "perf", "Ukryj wyszukiwanie na pasku zadań", "Więcej miejsca na pasku. Wyszukiwanie nadal działa z menu Start", false,
                D(CU, @"Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode", 0, null)),
            Reg("tbleft", "perf", "Pasek zadań po lewej", "Przycisk Start i ikony wyrównane do lewej (Windows 11)", false, D(CU, ADV, "TaskbarAl", 0, 1)),
            Reg("taskview", "perf", "Ukryj przycisk widoku zadań", "Skrót Win+Tab nadal działa", false, D(CU, ADV, "ShowTaskViewButton", 0, 1)),
            Reg("longpaths", "perf", "Obsługa długich ścieżek", "Zdejmuje limit 260 znaków w programach, które to obsługują", true,
                D(LM, @"SYSTEM\CurrentControlSet\Control\FileSystem", "LongPathsEnabled", 1, 0)),
            Reg("stickykeys", "perf", "Bez skrótu lepkich klawiszy", "Pięciokrotny Shift nie przerywa gry pytaniem. Działa po ponownym zalogowaniu", true,
                Sz(CU, @"Control Panel\Accessibility\StickyKeys", "Flags", "506", "510")),
            Reg("gamebar", "perf", "Pad nie otwiera Game Bar", "Przycisk Xbox na padzie nie uruchamia nakładki", false,
                D(CU, @"Software\Microsoft\GameBar", "UseNexusForGameBarEnabled", 0, 1)),
            Reg("syncads", "privacy", "Bez reklam w Eksploratorze", "Eksplorator nie pokazuje ofert OneDrive i usług Microsoftu", false,
                D(CU, ADV, "ShowSyncProviderNotifications", 0, 1)),
            Reg("smb1", "privacy", "Wyłącz stary protokół SMBv1", "Zwiększa bezpieczeństwo. Bardzo stare dyski sieciowe i drukarki mogą przestać działać", true,
                D(LM, @"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", "SMB1", 0, null)),
            Reg("officetel", "privacy", "Wyłącz telemetrię pakietu Office", "Office 2016 i nowszy nie wysyła danych diagnostycznych", false,
                D(CU, @"Software\Policies\Microsoft\Office\Common\ClientTelemetry", "SendTelemetry", 3, null)),
            Reg("firefoxtel", "privacy", "Wyłącz telemetrię Firefox", "Firefox pokaże informację o zarządzaniu przez organizację", true,
                D(LM, @"SOFTWARE\Policies\Mozilla\Firefox", "DisableTelemetry", 1, null)),
            Reg("chrometel", "privacy", "Wyłącz statystyki Google Chrome", "Chrome pokaże informację o zarządzaniu przez organizację", true,
                D(LM, @"SOFTWARE\Policies\Google\Chrome", "MetricsReportingEnabled", 0, null)),
            Reg("vstel", "privacy", "Wyłącz telemetrię Visual Studio", "Visual Studio nie wysyła statystyk użycia", false,
                D(LM, @"SOFTWARE\Policies\Microsoft\VisualStudio\SQM", "OptIn", 0, null)),
        };
        foreach (var s in Services)
        {
            using var k = LM.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + s.Svc);
            if (k != null) l.Add(Svc(s));
        }
        return l;
    }

    // wycofane pozycje: nie proponujemy ich, ale jeśli są włączone, zostają widoczne, żeby dało się je cofnąć
    static readonly HashSet<string> Retired =
    [
        "netthrottle", "powerthrottle", "svc_AssignedAccessManagerSvc", "svc_WalletService", "svc_wisvc",
        "svc_diagnosticshub.standardcollector.service"
    ];

    static bool SafeGet(Tweak t) { try { return t.Get(); } catch { return false; } }

    public static object List()
    {
        var states = new bool[All.Count];
        Parallel.For(0, All.Count, i => states[i] = SafeGet(All[i]));
        return All.Select((t, i) => new { id = t.Id, group = t.Group, name = t.Name, desc = t.Desc, restart = t.Restart, on = states[i] })
            .Where(t => t.on || !Retired.Contains(t.id)).ToArray();
    }

    public static bool Set(string id, bool on)
    {
        var t = All.FirstOrDefault(x => x.Id == id) ?? throw new InvalidOperationException("Nie znaleziono ustawienia");
        t.Set(on);
        var now = SafeGet(t);
        if (now != on) throw new InvalidOperationException("System nie zaakceptował zmiany");
        return now;
    }
}

public static class Actions
{
    public static object Run(string id)
    {
        switch (id)
        {
            case "restore":
                return RestorePoints.Create(null);
            case "pawnio":
            {
                // instalacja oficjalnego pakietu przez winget (sprawdza sumę SHA256 instalatora)
                int code;
                try
                {
                    code = Sys.Run("winget", "install --id namazso.PawnIO -e --source winget --silent --disable-interactivity --accept-source-agreements --accept-package-agreements", 600_000).Code;
                }
                catch (System.ComponentModel.Win32Exception) { code = -1; }
                if (Temps.PawnIO) return "Zainstalowano PawnIO — uruchom Tweakly ponownie";
                Process.Start(new ProcessStartInfo("https://pawnio.eu/") { UseShellExecute = true });
                throw new InvalidOperationException($"Nie udało się zainstalować automatycznie. Otwarto pawnio.eu: kod {code}");
            }
            case "rstrui":
                Process.Start(new ProcessStartInfo(Sys.Full("rstrui.exe")) { UseShellExecute = true });
                return "";
            case "dns":
                Sys.Run("ipconfig", "/flushdns");
                return "Wyczyszczono pamięć DNS";
            case "trim":
            {
                var r = Sys.Run("defrag", "/C /O /H", 1_800_000);
                if (r.Code != 0) throw new InvalidOperationException(r.Out.Length > 200 ? r.Out[^200..] : r.Out);
                return "Dyski zoptymalizowane";
            }
            case "explorer":
                Sys.Run("taskkill", "/f /im explorer.exe");
                Thread.Sleep(2500); // Windows zwykle sam wznawia powłokę
                if (Process.GetProcessesByName("explorer").Length == 0)
                    Process.Start(new ProcessStartInfo(Sys.Full("explorer.exe")) { UseShellExecute = true });
                return "Eksplorator uruchomiony ponownie";
            default:
                throw new InvalidOperationException("Nieznana akcja");
        }
    }
}

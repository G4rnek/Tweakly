using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace Tweakly;

/// <summary>
/// Lista programów, odinstalowanie oryginalnym deinstalatorem i wyszukiwanie pozostałości.
/// UI nigdy nie przekazuje ścieżek – usunąć można tylko pozycje znalezione przez ostatni skan (po numerze).
/// </summary>
public static class Uninstaller
{
    record App(string Id, string Name, string Version, string Publisher, long Size, string Date, string Location,
               string Command, bool Msi, string Hive, RegistryView View, string Key, string Icon = "");

    record Item(string Type, string Path, string Extra, bool Sure, RegistryHive Hive = default, RegistryView View = default);

    const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    static readonly object Gate = new();

    // dodatki preinstalowane w Windows, bez których system działa normalnie (nazwy pakietów)
    static readonly HashSet<string> JunkPackages = new(StringComparer.OrdinalIgnoreCase)
    {
        "Clipchamp.Clipchamp", "Microsoft.3DBuilder", "Microsoft.BingFinance", "Microsoft.BingNews", "Microsoft.BingSports",
        "Microsoft.Getstarted", "Microsoft.Microsoft3DViewer", "Microsoft.MicrosoftOfficeHub", "Microsoft.MicrosoftSolitaireCollection",
        "Microsoft.MixedReality.Portal", "Microsoft.News", "Microsoft.People", "Microsoft.Print3D", "Microsoft.SkypeApp",
        "Microsoft.WindowsFeedbackHub", "Microsoft.WindowsMaps", "Microsoft.ZuneVideo", "MicrosoftCorporationII.MicrosoftFamily",
        "king.com.CandyCrushSaga", "king.com.CandyCrushSodaSaga", "king.com.CandyCrushFriends"
    };

    // znane niechciane dodatki i "przyspieszacze" instalowane jako zwykłe programy (początek nazwy)
    static readonly string[] JunkPrograms =
    [
        "Advanced SystemCare", "Ask Toolbar", "ByteFence", "Driver Booster", "Driver Easy", "OneStart", "Reimage",
        "Restoro", "Segurazo", "Wave Browser", "WebDiscover"
    ];

    static bool Junk(App a) => a.Hive == "APPX"
        ? JunkPackages.Contains(a.Key.Split('_')[0])
        : JunkPrograms.Any(n => a.Name.StartsWith(n, StringComparison.OrdinalIgnoreCase));
    static Dictionary<string, App> apps = new();
    static List<Item> found = new();
    static string? foundFor;

    // ───────────────────────── lista ─────────────────────────

    public static object List()
    {
        var map = new Dictionary<string, App>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (hive, view) in new[] { ("HKLM", RegistryView.Registry64), ("HKLM", RegistryView.Registry32), ("HKCU", RegistryView.Default) })
        {
            using var root = Base(hive, view).OpenSubKey(UninstallPath);
            if (root == null) continue;
            foreach (var sub in root.GetSubKeyNames())
            {
                try
                {
                    using var k = root.OpenSubKey(sub);
                    if (k == null) continue;
                    var name = (k.GetValue("DisplayName") as string)?.Trim();
                    if (string.IsNullOrEmpty(name)) continue;
                    if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                    if (k.GetValue("ParentKeyName") != null) continue;
                    bool msi = k.GetValue("WindowsInstaller") is int w && w == 1 && Guid.TryParseExact(sub, "B", out _);
                    var cmd = k.GetValue("UninstallString") as string ?? "";
                    if (!msi && cmd.Length == 0) continue;
                    var ver = k.GetValue("DisplayVersion")?.ToString() ?? "";
                    if (!seen.Add(name + "|" + ver)) continue;
                    long size = k.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : 0;
                    var id = $"{hive}|{(int)view}|{sub}";
                    map[id] = new App(id, name, ver, k.GetValue("Publisher") as string ?? "", size,
                        k.GetValue("InstallDate") as string ?? "", Clean(k.GetValue("InstallLocation") as string),
                        cmd, msi, hive, view, sub, k.GetValue("DisplayIcon") as string ?? "");
                }
                catch { }
            }
        }
        foreach (var a in StoreApps()) map[a.Id] = a;
        lock (Gate) apps = map;
        return map.Values.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(a => new { id = a.Id, name = a.Name, version = a.Version, publisher = a.Publisher, size = a.Size, date = a.Date, store = a.Hive == "APPX", junk = Junk(a) })
            .ToArray();
    }

    public static Dictionary<string, string> Icons()
    {
        List<App> list;
        lock (Gate) list = apps.Values.ToList();
        var res = new Dictionary<string, string>();
        foreach (var a in list)
        {
            if (IconOf(a) is { } icon) res[a.Id] = icon;
        }
        return res;
    }

    /// <summary>Dopasowanie po nazwie (winget potrafi ją skrócić znakiem „…”).</summary>
    public static Dictionary<string, string> IconsFor(List<(string Id, string Name)> wanted)
    {
        bool empty;
        lock (Gate) empty = apps.Count == 0;
        if (empty) List();
        List<App> list;
        lock (Gate) list = apps.Values.ToList();
        var res = new Dictionary<string, string>();
        foreach (var (id, name) in wanted)
        {
            var n = Norm(name);
            var match = list.FirstOrDefault(a => Norm(a.Name) == n)
                ?? list.FirstOrDefault(a => name.EndsWith('…') && n.Length >= 5 && Norm(a.Name).StartsWith(n))
                ?? list.FirstOrDefault(a => AppKey(a.Name) is var k && k.Length >= 4 && k == AppKey(name));
            if (match != null && IconOf(match) is { } icon) res[id] = icon;
        }
        return res;
    }

    /// <summary>Dodatkowe źródła ikon: skrót w menu Start, wpis instalatora MSI, pliki .exe programu.</summary>
    static string? Fallback(App a)
    {
        try
        {
            var key = AppKey(a.Name);
            var opt = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
            foreach (var place in new[] { Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.Programs,
                         Environment.SpecialFolder.CommonDesktopDirectory, Environment.SpecialFolder.DesktopDirectory }.Select(Folder).Where(Directory.Exists))
                foreach (var lnk in Directory.EnumerateFiles(place, "*.lnk", opt))
                    if (AppKey(Path.GetFileNameWithoutExtension(lnk)) == key && AppIcons.FromFile(Startup.Target(lnk)) is { } s) return s;

            if (a.Msi && Guid.TryParse(a.Key, out var guid))
            {
                // Windows Installer trzyma GUID z poprzestawianymi znakami
                var g = guid.ToString("N").ToUpperInvariant();
                string R(int from, int len) => new(g.Substring(from, len).Reverse().ToArray());
                var packed = R(0, 8) + R(8, 4) + R(12, 4) + string.Concat(Enumerable.Range(0, 8).Select(i => R(16 + i * 2, 2)));
                using var p = Registry.ClassesRoot.OpenSubKey(@"Installer\Products\" + packed);
                if (p?.GetValue("ProductIcon") is string pi && AppIcons.FromFile(pi) is { } m) return m;
            }

            if (a.Location.Length > 0 && Directory.Exists(a.Location))
            {
                opt.MaxRecursionDepth = 5;
                var exes = Directory.EnumerateFiles(a.Location, "*.exe", opt).Take(300)
                    .Where(f => !Path.GetFileName(f).Contains("unins", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(f => Norm(Path.GetFileNameWithoutExtension(f)) is var n && n.Length > 3 && key.Contains(n))
                    .ThenByDescending(f => new FileInfo(f).Length).Take(5);
                foreach (var f in exes) if (AppIcons.FromFile(f) is { } x) return x;
            }
        }
        catch { }
        return null;
    }

    /// <summary>Czy na liście programów jest pozycja o tej nazwie (winget nie rozpoznaje wszystkich instalacji).</summary>
    public static Func<string, bool> Matcher()
    {
        List();
        List<App> list;
        lock (Gate) list = apps.Values.ToList();
        var names = list.Select(a => AppKey(a.Name)).ToHashSet();
        return name => names.Contains(AppKey(name));
    }

    static string? IconOf(App a)
    {
            var icon = a.Hive == "APPX" ? AppIcons.FromPackage(a.Location) : AppIcons.FromFile(a.Icon);
            // zapas: program z folderu instalacji o pasującej nazwie, potem deinstalator
            if (icon == null && a.Hive != "APPX")
            {
                try
                {
                    var exe = a.Location.Length == 0 || !Directory.Exists(a.Location) ? null :
                        Directory.EnumerateFiles(a.Location, "*.exe").FirstOrDefault(f => Norm(Path.GetFileNameWithoutExtension(f)) is var n && n.Length > 2 && AppKey(a.Name).Contains(n));
                    if (exe != null) icon = AppIcons.FromFile(exe);
                }
                catch { }
                if (icon == null && !a.Msi) icon = AppIcons.FromFile(Split(a.Command).Item1);
            }
            return icon ?? (a.Hive == "APPX" ? null : Fallback(a));
    }

    static IEnumerable<App> StoreApps()
    {
        var res = new List<App>();
        try
        {
            var r = Sys.Run("powershell", "-NoProfile -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8; ConvertTo-Json -Compress @(Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -eq 'Store' } | Select-Object Name,PackageFullName,Version,PublisherId,InstallLocation)\"", 60_000);
            int start = r.Out.IndexOf('[');
            if (r.Code != 0 || start < 0) return res;
            using var doc = JsonDocument.Parse(r.Out[start..]);
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                string S(string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                var full = S("PackageFullName");
                var name = S("Name");
                if (full.Length == 0) continue;
                // "Microsoft.WindowsCalculator" → "Windows Calculator"
                var nice = Regex.Replace(name[(name.LastIndexOf('.') + 1)..], "(?<=[a-z])(?=[A-Z])", " ");
                res.Add(new App("APPX|" + full, nice.Length < 2 ? name : nice, S("Version"), name.Split('.')[0], 0, "", S("InstallLocation"),
                    "", false, "APPX", RegistryView.Default, full));
            }
        }
        catch { }
        return res;
    }

    static RegistryKey Base(string hive, RegistryView view) =>
        RegistryKey.OpenBaseKey(hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser, view);

    static App Get(string id)
    {
        lock (Gate) return apps.TryGetValue(id, out var a) ? a : throw new InvalidOperationException("Nie znaleziono programu");
    }

    static bool Installed(App a)
    {
        if (a.Hive == "APPX")
            return Sys.Run("powershell", $"-NoProfile -Command \"if (Get-AppxPackage | Where-Object PackageFullName -eq '{a.Key}') {{ exit 1 }}\"", 60_000).Code != 0;
        using var k = Base(a.Hive, a.View).OpenSubKey(UninstallPath + "\\" + a.Key);
        return k != null;
    }

    // ───────────────────────── odinstalowanie ─────────────────────────

    public static object Uninstall(string id, bool restorePoint)
    {
        var a = Get(id);
        if (restorePoint) Actions.Run("restore");

        if (a.Hive == "APPX")
        {
            if (!Regex.IsMatch(a.Key, @"^[A-Za-z0-9._~\-]+$")) throw new InvalidOperationException("Nie znaleziono programu");
            var r = Sys.Run("powershell", $"-NoProfile -Command \"$ErrorActionPreference='Stop'; Remove-AppxPackage -Package '{a.Key}'\"", 300_000);
            if (r.Code != 0) throw new InvalidOperationException("Nie udało się odinstalować: " + Short(r.Out));
        }
        else
        {
            string file, args;
            if (a.Msi) { file = "msiexec.exe"; args = "/x " + a.Key; }
            else (file, args) = Split(a.Command);

            // deinstalator już nie istnieje – uszkodzony wpis, można tylko posprzątać
            if (Path.IsPathFullyQualified(file) && !File.Exists(file)) return new { removed = false, broken = true };

            try
            {
                file = Sys.Full(file);
                if (!File.Exists(file)) throw new FileNotFoundException(file);
                using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file) });
                p?.WaitForExit(30 * 60 * 1000);
            }
            catch (Exception ex) { throw new InvalidOperationException("Nie udało się odinstalować: " + ex.Message); }

            // niektóre deinstalatory uruchamiają kopię siebie i kończą się od razu
            for (int i = 0; i < 20 && Installed(a); i++) Thread.Sleep(500);
        }
        return new { removed = !Installed(a), broken = false };
    }

    public static object Check(string id) => new { removed = !Installed(Get(id)), broken = false };

    internal static (string, string) Split(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 0) return (cmd[1..end], cmd[(end + 1)..].Trim());
        }
        var m = Regex.Match(cmd, @"^(.+?\.(exe|cmd|bat|com))(\s+.*)?$", RegexOptions.IgnoreCase);
        if (m.Success) return (m.Groups[1].Value, m.Groups[3].Value.Trim());
        int sp = cmd.IndexOf(' ');
        return sp < 0 ? (cmd, "") : (cmd[..sp], cmd[(sp + 1)..]);
    }

    // ───────────────────────── pozostałości ─────────────────────────

    static string Clean(string? p)
    {
        p = Environment.ExpandEnvironmentVariables((p ?? "").Trim().Trim('"'));
        if (p.Length < 4 || !Path.IsPathFullyQualified(p) || p.StartsWith(@"\\")) return "";
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)); } catch { return ""; }
    }

    static string Norm(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>Nazwa bez wersji, architektury i dopisków w nawiasach.</summary>
    static string AppKey(string name)
    {
        name = Regex.Replace(name, @"\([^)]*\)|\[[^\]]*\]", " ");
        name = Regex.Replace(name, @"\b(x64|x86|64-bit|32-bit|version|wersja)\b", " ", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\bv?\d+(\.\d+)+\b", " ");
        return Norm(name);
    }

    static readonly HashSet<string> Protected = new(new[]
    {
        "microsoft", "windows", "windowsnt", "commonfiles", "common", "packages", "temp", "classes", "policies", "wow6432node",
        "programs", "system", "system32", "google", "intel", "amd", "nvidia", "nvidiacorporation", "adobe", "mozilla", "apple",
        "clients", "registeredapplications", "windowsapps", "modifiablewindowsapps", "internetexplorer", "windowsdefender",
        "packagecache", "installshieldinstallationinformation", "dotnet", "desktop", "documents", "downloads", "startup"
    });

    static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    static string[] FileRoots() => new[]
    {
        Folder(Environment.SpecialFolder.ProgramFiles), Folder(Environment.SpecialFolder.ProgramFilesX86),
        Folder(Environment.SpecialFolder.CommonApplicationData), Folder(Environment.SpecialFolder.LocalApplicationData),
        Folder(Environment.SpecialFolder.ApplicationData),
        Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Programs")
    }.Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    static bool Inside(string path, string dir) =>
        path.Equals(dir, StringComparison.OrdinalIgnoreCase) || path.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Czy folder wolno w ogóle zaproponować do usunięcia.</summary>
    static bool SafeDir(string p, List<string> others)
    {
        if (p.Length == 0 || !Directory.Exists(p)) return false;
        var info = new DirectoryInfo(p);
        if (info.Parent == null || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        if (Protected.Contains(Norm(info.Name))) return false;
        if (Inside(p, Folder(Environment.SpecialFolder.Windows))) return false;
        // nie może to być (ani zawierać) folder systemowy lub profil użytkownika
        var important = FileRoots().Concat(new[]
        {
            Folder(Environment.SpecialFolder.Windows), Folder(Environment.SpecialFolder.UserProfile),
            Folder(Environment.SpecialFolder.DesktopDirectory), Folder(Environment.SpecialFolder.MyDocuments),
            Folder(Environment.SpecialFolder.MyPictures), Folder(Environment.SpecialFolder.MyMusic), Folder(Environment.SpecialFolder.MyVideos),
            Path.Combine(Folder(Environment.SpecialFolder.UserProfile), "Downloads"), AppContext.BaseDirectory
        });
        if (important.Any(i => i.Length > 0 && Inside(Path.TrimEndingDirectorySeparator(i), p))) return false;
        // nie może zawierać innego zainstalowanego programu ani w nim leżeć
        return !others.Any(o => Inside(o, p) || Inside(p, o));
    }

    /// <summary>true = pewne dopasowanie, false = możliwe, null = brak.</summary>
    static bool? Match(string candidate, string key, List<string> otherKeys)
    {
        var n = Norm(candidate);
        if (key.Length < 3 || n.Length < 3 || Protected.Contains(n)) return null;
        if (otherKeys.Contains(n) && n != key) return null;
        if (n == key) return !otherKeys.Contains(key);
        if (key.Length >= 5 && n.Contains(key) && !otherKeys.Any(o => o.Length > key.Length && n.Contains(o))) return false;
        return null;
    }

    static IEnumerable<string> Dirs(string p) { try { return Directory.GetDirectories(p); } catch { return Array.Empty<string>(); } }

    public static object Scan(string id)
    {
        var a = Get(id);
        if (Installed(a) && !(a.Hive != "APPX" && !a.Msi && Path.IsPathFullyQualified(Split(a.Command).Item1) && !File.Exists(Split(a.Command).Item1)))
            throw new InvalidOperationException("Program jest nadal zainstalowany");
        return Analyze(a);
    }

    static object Analyze(App a)
    {
        List<App> rest;
        lock (Gate) rest = apps.Values.Where(x => x.Id != a.Id).ToList();
        var others = rest.Select(x => x.Location).Where(x => x.Length > 0).ToList();
        var otherKeys = rest.Select(x => AppKey(x.Name)).ToList();
        var key = AppKey(a.Name);
        var pub = Norm(Regex.Replace(a.Publisher, @"\b(inc|llc|ltd|gmbh|corp|corporation|co|s\.?a)\b\.?", " ", RegexOptions.IgnoreCase));
        var list = new List<Item>();
        void Add(Item i)
        {
            if (!list.Any(x => x.Type == i.Type && x.Path.Equals(i.Path, StringComparison.OrdinalIgnoreCase) && x.Extra == i.Extra && x.View == i.View)) list.Add(i);
        }

        // 1. folder instalacji
        var loc = a.Hive == "APPX" ? "" : a.Location;
        if (SafeDir(loc, others))
        {
            // zaznaczamy tylko, gdy nazwa pasuje albo w środku leży deinstalator;
            // folder o nazwie wydawcy (np. "Epic Games") może zawierać inne programy i gry
            var leaf = Norm(Path.GetFileName(loc));
            bool known = Match(leaf, key, otherKeys) == true ||
                (leaf != pub && !a.Msi && a.Command.Contains(loc + "\\", StringComparison.OrdinalIgnoreCase));
            Add(new Item("folder", loc, "", known));
        }
        else loc = "";

        // 2. foldery w Program Files, ProgramData i AppData (także wewnątrz folderu wydawcy)
        if (a.Hive == "APPX")
        {
            var family = a.Key.Split('_');
            var data = Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Packages", family[0] + "_" + family[^1]);
            if (Directory.Exists(data)) Add(new Item("folder", data, "", true));
        }
        else
        {
            foreach (var root in FileRoots())
                foreach (var d in Dirs(root))
                {
                    var name = Path.GetFileName(d);
                    var m = Match(name, key, otherKeys);
                    if (m != null && SafeDir(d, others)) Add(new Item("folder", d, "", m.Value));
                    if (pub.Length >= 3 && Norm(name).StartsWith(pub))
                        foreach (var s in Dirs(d))
                        {
                            var sm = Match(Path.GetFileName(s), key, otherKeys);
                            if (sm != null && SafeDir(s, others)) Add(new Item("folder", s, "", sm.Value));
                        }
                }

            // 3. rejestr
            foreach (var (hive, view) in new[] { (RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32) })
            {
                try
                {
                    using var b = RegistryKey.OpenBaseKey(hive, view);
                    using var sw = b.OpenSubKey("SOFTWARE");
                    if (sw == null) continue;
                    foreach (var n in sw.GetSubKeyNames())
                    {
                        var m = Match(n, key, otherKeys);
                        if (m != null) Add(new Item("key", @"SOFTWARE\" + n, "", m.Value, hive, view));
                        if (pub.Length >= 3 && Norm(n).StartsWith(pub))
                        {
                            using var pk = sw.OpenSubKey(n);
                            foreach (var s in pk?.GetSubKeyNames() ?? Array.Empty<string>())
                            {
                                var sm = Match(s, key, otherKeys);
                                if (sm != null) Add(new Item("key", $@"SOFTWARE\{n}\{s}", "", sm.Value, hive, view));
                            }
                        }
                    }
                    // autostart wskazujący na folder programu
                    const string run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
                    using var rk = b.OpenSubKey(run);
                    if (rk != null && loc.Length > 0)
                        foreach (var v in rk.GetValueNames())
                            if ((rk.GetValue(v)?.ToString() ?? "").Contains(loc + "\\", StringComparison.OrdinalIgnoreCase))
                                Add(new Item("value", run, v, true, hive, view));
                }
                catch { }
            }
            // wpis odinstalowania, jeśli został
            var ah = a.Hive == "HKLM" ? RegistryHive.LocalMachine : RegistryHive.CurrentUser;
            using (var b = RegistryKey.OpenBaseKey(ah, a.View))
            using (var uk = b.OpenSubKey(UninstallPath + "\\" + a.Key))
                if (uk != null) Add(new Item("key", UninstallPath + "\\" + a.Key, "", true, ah, a.View));

            // 4. usługi uruchamiane z folderu programu
            if (loc.Length > 0)
            {
                using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
                foreach (var n in services?.GetSubKeyNames() ?? Array.Empty<string>())
                {
                    try
                    {
                        using var s = services!.OpenSubKey(n);
                        var img = (s?.GetValue("ImagePath")?.ToString() ?? "").Trim('"');
                        if (img.StartsWith(@"\??\")) img = img[4..];
                        if (img.StartsWith(loc + "\\", StringComparison.OrdinalIgnoreCase))
                            Add(new Item("service", @"SYSTEM\CurrentControlSet\Services\" + n, n, true, RegistryHive.LocalMachine, RegistryView.Registry64));
                    }
                    catch { }
                }
            }
        }

        // 5. skróty w menu Start i na pulpicie
        var places = new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory };
        // aplikacje ze Sklepu nie tworzą skrótów .lnk
        foreach (var place in places.Select(Folder).Where(p => a.Hive != "APPX" && Directory.Exists(p)))
        {
            try
            {
                var opt = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true };
                foreach (var f in Directory.EnumerateFiles(place, "*.lnk", opt))
                {
                    var m = Match(Path.GetFileNameWithoutExtension(f), key, otherKeys);
                    if (m != null) Add(new Item("file", f, "", m.Value));
                }
                foreach (var d in Directory.EnumerateDirectories(place, "*", opt))
                {
                    var m = Match(Path.GetFileName(d), key, otherKeys);
                    // na pulpicie foldery to zwykle dane użytkownika – pomijamy
                    if (m != null && place.EndsWith("Programs", StringComparison.OrdinalIgnoreCase) && SafeDir(d, others))
                        Add(new Item("folder", d, "", m.Value));
                }
            }
            catch { }
        }

        lock (Gate) { found = list; foundFor = a.Id; }
        return list.Select((x, i) => new { index = i, type = x.Type, path = Display(x), sure = x.Sure, size = x.Type is "folder" or "file" ? SizeOf(x.Path) : 0 }).ToArray();
    }

    static string Display(Item x)
    {
        if (x.Type is "folder" or "file") return x.Path;
        var hive = x.Hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";
        var path = x.View == RegistryView.Registry32 ? x.Path.Replace(@"SOFTWARE\", @"SOFTWARE\WOW6432Node\") : x.Path;
        return x.Type == "value" ? $@"{hive}\{path} → {x.Extra}" : $@"{hive}\{path}";
    }

    static long SizeOf(string p)
    {
        try
        {
            if (File.Exists(p)) return new FileInfo(p).Length;
            var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            return new DirectoryInfo(p).EnumerateFiles("*", opt).Sum(f => f.Length);
        }
        catch { return 0; }
    }

    // ───────────────────────── usuwanie ─────────────────────────

    /// <summary>Pliki trafiają do Kosza, klucze rejestru są przed usunięciem eksportowane do plików .reg.</summary>
    public static object Delete(string id, int[] indexes)
    {
        List<Item> items;
        lock (Gate)
        {
            if (foundFor != id) throw new InvalidOperationException("Najpierw wykonaj skan");
            items = indexes.Distinct().Where(i => i >= 0 && i < found.Count).Select(i => found[i]).ToList();
            found = new(); foundFor = null;
        }
        var backup = Path.Combine(Folder(Environment.SpecialFolder.LocalApplicationData), "Tweakly", "Backups", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        int done = 0, failed = 0, n = 0;
        // najpierw usługi, potem rejestr, na końcu pliki
        foreach (var x in items.OrderBy(x => x.Type switch { "service" => 0, "value" => 1, "key" => 2, _ => 3 }))
        {
            try
            {
                if (x.Type == "folder")
                {
                    if (Directory.Exists(x.Path)) FileSystem.DeleteDirectory(x.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                }
                else if (x.Type == "file")
                {
                    if (File.Exists(x.Path)) FileSystem.DeleteFile(x.Path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                }
                else
                {
                    Directory.CreateDirectory(backup);
                    var full = (x.Hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU") + "\\" + x.Path;
                    var view = x.View == RegistryView.Registry32 ? " /reg:32" : x.View == RegistryView.Registry64 ? " /reg:64" : "";
                    var file = Path.Combine(backup, $"{++n}.reg");
                    // bez kopii zapasowej nie usuwamy
                    if (Sys.Run("reg.exe", $"export \"{full}\" \"{file}\" /y{view}", 30_000).Code != 0) { failed++; continue; }
                    using var b = RegistryKey.OpenBaseKey(x.Hive, x.View);
                    if (x.Type == "service")
                    {
                        Sys.Run("sc.exe", $"stop \"{x.Extra}\"", 15_000);
                        if (Sys.Run("sc.exe", $"delete \"{x.Extra}\"", 15_000).Code != 0) { failed++; continue; }
                    }
                    else if (x.Type == "value")
                    {
                        using var k = b.OpenSubKey(x.Path, true);
                        k?.DeleteValue(x.Extra, false);
                    }
                    else b.DeleteSubKeyTree(x.Path, false);
                }
                done++;
            }
            catch { failed++; }
        }
        return new { done, failed };
    }

    static string Short(string s) => s.Length > 200 ? s[..200] : s;
}

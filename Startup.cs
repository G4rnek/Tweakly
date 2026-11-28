using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace Tweakly;

/// <summary>
/// Autostart: klucze Run, foldery Autostart, zadania Harmonogramu (logowanie/start systemu)
/// i zadania startowe aplikacji ze Sklepu. UI przekazuje tylko identyfikatory z ostatniej listy.
/// </summary>
public static class Startup
{
    record Entry(string Id, string Kind, string Name, string Cmd, string Scope, bool On, bool Missing,
                 string IconPath = "", RegistryKey? Root = null, string Key = "", string Approved = "", string Extra = "");

    static readonly object Gate = new();
    static Dictionary<string, Entry> entries = new();

    static readonly RegistryKey CU = Registry.CurrentUser, LM = Registry.LocalMachine;
    const string Appr = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    const string StoreRoot = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

    static readonly (RegistryKey Root, string Run, string Approved, string Scope)[] RunKeys =
    [
        (CU, @"Software\Microsoft\Windows\CurrentVersion\Run", Appr + "Run", "Bieżący użytkownik"),
        (LM, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Appr + "Run", "Wszyscy użytkownicy"),
        (LM, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", Appr + "Run32", "Wszyscy (32-bit)"),
        (CU, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", Appr + "Run32", "Bieżący użytkownik"),
    ];

    static bool Approved(RegistryKey root, string path, string name)
    {
        using var k = root.OpenSubKey(path);
        return k?.GetValue(name) is not byte[] b || b.Length == 0 || (b[0] & 1) == 0;
    }

    /// <summary>true tylko wtedy, gdy mamy pełną lokalną ścieżkę i pliku na pewno nie ma.</summary>
    static bool Gone(string path)
    {
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        return Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") && Path.HasExtension(path) &&
               Directory.Exists(Path.GetPathRoot(path)) && !File.Exists(path);
    }

    public static object List()
    {
        var res = new List<Entry>();
        var seen = new HashSet<string>();

        for (int i = 0; i < RunKeys.Length; i++)
        {
            var s = RunKeys[i];
            using var k = s.Root.OpenSubKey(s.Run);
            if (k == null) continue;
            foreach (var n in k.GetValueNames())
            {
                var cmd = k.GetValue(n)?.ToString() ?? "";
                // HKCU\WOW6432Node bywa odbiciem zwykłego klucza
                if (n.Length == 0 || !seen.Add($"{s.Root.Name}|{n}|{cmd}")) continue;
                var exe = Uninstaller.Split(cmd).Item1;
                res.Add(new Entry($"run{i}|{n}", "run", n, cmd, s.Scope, Approved(s.Root, s.Approved, n), Gone(exe), exe, s.Root, s.Run, s.Approved, n));
            }
        }

        foreach (var (folder, root, scope, i) in new[] {
            (Environment.SpecialFolder.Startup, CU, "Bieżący użytkownik", 0),
            (Environment.SpecialFolder.CommonStartup, LM, "Wszyscy użytkownicy", 1) })
        {
            var dir = Environment.GetFolderPath(folder);
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir))
            {
                var file = Path.GetFileName(f);
                if (file.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var target = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Target(f) : f;
                res.Add(new Entry($"dir{i}|{file}", "folder", Path.GetFileNameWithoutExtension(file), target.Length > 0 ? target : f, scope,
                    Approved(root, Appr + "StartupFolder", file), target.Length > 0 && Gone(target), target, root, f, Appr + "StartupFolder", file));
            }
        }

        PowerShellEntries(res);
        lock (Gate) entries = res.ToDictionary(e => e.Id);
        return res.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(e => new { id = e.Id, kind = e.Kind, name = e.Name, cmd = e.Cmd, scope = e.Scope, on = e.On, missing = e.Missing }).ToArray();
    }

    internal static string Target(string lnk)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            return (string)shell.CreateShortcut(lnk).TargetPath;
        }
        catch { return ""; }
    }

    static (int Code, string Out) Ps(string script) =>
        Sys.Run("powershell", "-NoProfile -NonInteractive -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes("$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " + script)), 60_000);

    // apostrofy (także typograficzne) kończą napis w PowerShellu – trzeba je podwoić
    static string Q(string s) => "'" + System.Text.RegularExpressions.Regex.Replace(s, "['‘’‚‛]", "$0$0") + "'";

    static void PowerShellEntries(List<Entry> res)
    {
        // zadania uruchamiane przy logowaniu lub starcie, bez systemowych \Microsoft\
        const string script = @"
$t = @(Get-ScheduledTask | Where-Object { $_.TaskPath -notlike '\Microsoft\*' -and ($_.Triggers | Where-Object { $_.CimClass.CimClassName -in 'MSFT_TaskLogonTrigger','MSFT_TaskBootTrigger' }) } | ForEach-Object {
  $a = $_.Actions | Select-Object -First 1
  [pscustomobject]@{ n=$_.TaskName; p=$_.TaskPath; e=[string]$a.Execute; a=[string]$a.Arguments; on=($_.State -ne 'Disabled') } })
$s = @(Get-AppxPackage | ForEach-Object { [pscustomobject]@{ f=$_.PackageFamilyName; n=$_.Name; l=$_.InstallLocation } })
ConvertTo-Json -Compress -Depth 3 @{ tasks=$t; apps=$s }";
        try
        {
            var r = Ps(script);
            int start = r.Out.IndexOf('{');
            if (start < 0) return;
            using var doc = JsonDocument.Parse(r.Out[start..(r.Out.LastIndexOf('}') + 1)]);
            static string S(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

            foreach (var t in doc.RootElement.GetProperty("tasks").EnumerateArray())
            {
                string name = S(t, "n"), path = S(t, "p"), exe = S(t, "e");
                res.Add(new Entry("task|" + path + name, "task", name, (exe + " " + S(t, "a")).Trim(), "Harmonogram zadań",
                    t.GetProperty("on").GetBoolean(), exe.Length > 0 && Gone(exe), exe, null, path, "", name));
            }

            var apps = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in doc.RootElement.GetProperty("apps").EnumerateArray()) apps[S(a, "f")] = (S(a, "n"), S(a, "l"));
            using var root = CU.OpenSubKey(StoreRoot);
            foreach (var family in root?.GetSubKeyNames() ?? [])
            {
                if (!apps.TryGetValue(family, out var app)) continue;
                using var fk = root!.OpenSubKey(family);
                foreach (var task in fk?.GetSubKeyNames() ?? [])
                {
                    using var tk = fk!.OpenSubKey(task);
                    // tylko klucze zadań startowych mają razem State i LastDisabledTime / UserEnabledStartupOnce
                    if (tk?.GetValue("State") is not int state || tk.GetValue("UserEnabledStartupOnce") == null && tk.GetValue("LastDisabledTime") == null) continue;
                    var nice = app.Item1[(app.Item1.LastIndexOf('.') + 1)..];
                    res.Add(new Entry($"store|{family}|{task}", "store", nice, app.Item1, "Aplikacja ze Sklepu",
                        state is 2 or 4, false, app.Item2, CU, $@"{StoreRoot}\{family}\{task}", "", task));
                }
            }
        }
        catch { }
    }

    public static Dictionary<string, string> Icons()
    {
        List<Entry> list;
        lock (Gate) list = entries.Values.ToList();
        var res = new Dictionary<string, string>();
        foreach (var e in list)
        {
            var icon = e.Kind == "store" ? AppIcons.FromPackage(e.IconPath) : AppIcons.FromFile(e.IconPath);
            if (icon != null) res[e.Id] = icon;
        }
        return res;
    }

    static Entry Get(string id)
    {
        lock (Gate) return entries.TryGetValue(id, out var e) ? e : throw new InvalidOperationException("Nie znaleziono ustawienia");
    }

    public static bool Set(string id, bool on)
    {
        var e = Get(id);
        if (e.Kind == "task")
        {
            var verb = on ? "Enable-ScheduledTask" : "Disable-ScheduledTask";
            if (Ps($"$ErrorActionPreference='Stop'; {verb} -TaskName {Q(e.Extra)} -TaskPath {Q(e.Key)} | Out-Null").Code != 0)
                throw new InvalidOperationException("System nie zaakceptował zmiany");
        }
        else if (e.Kind == "store")
        {
            using var k = CU.OpenSubKey(e.Key, true) ?? throw new InvalidOperationException("Nie znaleziono ustawienia");
            k.SetValue("State", on ? 2 : 1, RegistryValueKind.DWord);
        }
        else
        {
            using var k = e.Root!.CreateSubKey(e.Approved, true);
            var data = new byte[12];
            data[0] = (byte)(on ? 2 : 3);
            if (!on) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
            k.SetValue(e.Extra, data, RegistryValueKind.Binary);
        }
        return on;
    }

    /// <summary>Trwale usuwa wpis z autostartu (z kopią zapasową). Programu nie odinstalowuje.</summary>
    public static bool Remove(string id)
    {
        var e = Get(id);
        var backup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tweakly", "Backups",
            "startup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        switch (e.Kind)
        {
            case "run":
                Directory.CreateDirectory(backup);
                var hive = e.Root == LM ? "HKLM" : "HKCU";
                if (Sys.Run("reg.exe", $"export \"{hive}\\{e.Key}\" \"{Path.Combine(backup, "run.reg")}\" /y /reg:64", 30_000).Code != 0)
                    throw new InvalidOperationException("Nie udało się utworzyć kopii zapasowej");
                using (var k = e.Root!.OpenSubKey(e.Key, true)) k?.DeleteValue(e.Extra, false);
                break;
            case "folder":
                if (File.Exists(e.Key)) FileSystem.DeleteFile(e.Key, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                break;
            case "task":
                Directory.CreateDirectory(backup);
                var xml = Path.Combine(backup, "task.xml");
                var r = Ps($"$ErrorActionPreference='Stop'; Export-ScheduledTask -TaskName {Q(e.Extra)} -TaskPath {Q(e.Key)} | Set-Content -LiteralPath {Q(xml)}; " +
                           $"Unregister-ScheduledTask -TaskName {Q(e.Extra)} -TaskPath {Q(e.Key)} -Confirm:$false");
                if (r.Code != 0) throw new InvalidOperationException("System nie zaakceptował zmiany");
                return true;
            default:
                throw new InvalidOperationException("System nie zaakceptował zmiany");
        }
        using (var a = e.Root!.OpenSubKey(e.Approved, true)) a?.DeleteValue(e.Extra, false);
        return true;
    }
}

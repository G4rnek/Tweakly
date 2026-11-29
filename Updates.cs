using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Tweakly;

/// <summary>Aktualizacje programów przez winget.</summary>
public static class Updates
{
    static readonly object Gate = new();
    static HashSet<string> known = new();

    static List<(string Id, string Name)> names = new();

    /// <summary>Ikony bierzemy z zainstalowanych programów o tej samej nazwie.</summary>
    public static Dictionary<string, string> Icons()
    {
        List<(string, string)> list;
        lock (Gate) list = names.ToList();
        var res = Uninstaller.IconsFor(list);
        const string appInstaller = "Microsoft.AppInstaller";
        if (!res.ContainsKey(appInstaller) && list.Any(x => x.Item1 == appInstaller))
        {
            var dir = Sys.Run("powershell", "-NoProfile -Command \"(Get-AppxPackage Microsoft.DesktopAppInstaller).InstallLocation\"", 30_000).Out.Trim();
            if (AppIcons.FromPackage(dir) is { } icon) res[appInstaller] = icon;
        }
        return res;
    }

    internal static (int Code, string Out) Winget(string args, int timeout)
    {
        var psi = new ProcessStartInfo(Sys.Full("winget"), args + " --disable-interactivity --accept-source-agreements")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        try
        {
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeout)) { try { p.Kill(true); } catch { } return (-1, ""); }
            return (p.ExitCode, o.Result + e.Result);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException("Brak narzędzia winget na tym komputerze");
        }
    }

    public static object List()
    {
        var r = Winget("upgrade", 120_000);
        // wiersz tabeli: Nazwa  Id  Wersja  Dostępna  Źródło (czytany od prawej, bo nazwa ma spacje)
        var row = new Regex(@"^(?<name>.+?)\s+(?<id>\S+)\s+(?<ver>(?:[<>]\s)?\S+)\s+(?<new>\S+)\s+(?<src>winget|msstore)\s*$");
        var list = new List<(string Name, string Id, string Ver, string New)>();
        foreach (var raw in r.Out.Split('\n'))
        {
            // pasek postępu nadpisuje linię znakiem \r
            var line = raw.TrimEnd('\r');
            line = line[(line.LastIndexOf('\r') + 1)..];
            var m = row.Match(line);
            if (!m.Success || !Regex.IsMatch(m.Groups["id"].Value, @"^[A-Za-z0-9][A-Za-z0-9.+_\-]*$")) continue;
            list.Add((m.Groups["name"].Value.Trim(), m.Groups["id"].Value, m.Groups["ver"].Value, m.Groups["new"].Value));
        }
        if (list.Count == 0 && r.Code == -1) throw new InvalidOperationException("Przekroczono czas");
        lock (Gate) { known = list.Select(x => x.Id).ToHashSet(); names = list.Select(x => (x.Id, x.Name)).ToList(); }
        return list.Select(x => new { id = x.Id, name = x.Name, version = x.Ver, available = x.New }).ToArray();
    }

    public static bool Upgrade(string id)
    {
        lock (Gate) if (!known.Contains(id)) throw new InvalidOperationException("Nie znaleziono programu");
        var r = Winget($"upgrade --id {id} -e --silent --accept-package-agreements", 1_800_000);
        if (r.Code != 0) throw new InvalidOperationException($"Aktualizacja nie powiodła się: {id} (0x{r.Code:X8})");
        return true;
    }
}

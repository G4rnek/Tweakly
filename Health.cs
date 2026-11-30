using System.Text.Json;
using Microsoft.Win32;

namespace Tweakly;

/// <summary>
/// Sprawdzenia do wyniku zdrowia komputera. Tylko odczyt.
/// Sprawdzenie, którego nie da się wykonać, jest pomijane i nie odejmuje punktów.
/// Temperatury dolicza interfejs na podstawie bieżących odczytów.
/// </summary>
public static class Health
{
    public record Finding(string Id, int Penalty, double Value);

    public static object Check()
    {
        Func<Finding?>[] checks = [Space, Disks, Autostart, Junk, Points, Restart];
        var found = new Finding?[checks.Length];
        var done = 0;
        Parallel.For(0, checks.Length, new ParallelOptions { MaxDegreeOfParallelism = 2 }, i =>
        {
            try { found[i] = checks[i](); Interlocked.Increment(ref done); }
            catch { }
        });
        return new { items = found.Where(f => f is { Penalty: > 0 }).OrderByDescending(f => f!.Penalty).ToArray(), checkedCount = done };
    }

    /// <summary>Wolne miejsce na dysku z Windowsem (wartość: procent).</summary>
    static Finding Space()
    {
        var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        var free = 100.0 * d.AvailableFreeSpace / d.TotalSize;
        return new("space", free < 10 ? 25 : free < 20 ? 10 : 0, Math.Round(free));
    }

    /// <summary>Błędy lub zużycie dysków (wartość: największe zużycie w %).</summary>
    static Finding? Disks()
    {
        var disks = DiskSmart.Read();
        if (disks.Count == 0) return null;
        var used = disks.Max(d => d.Used ?? 0);
        var broken = disks.Any(d => d.Warning || d.Errors > 0);
        return new("disk", broken || used >= 90 ? 30 : used >= 70 ? 10 : 0, Math.Round(used));
    }

    static Finding Autostart()
    {
        var on = JsonSerializer.SerializeToElement(Startup.List()).EnumerateArray()
            .Count(e => e.GetProperty("on").GetBoolean() && !e.GetProperty("missing").GetBoolean());
        return new("startup", on > 12 ? 10 : on > 7 ? 5 : 0, on);
    }

    /// <summary>Pliki, które Czyszczenie zaznacza domyślnie (wartość: bajty).</summary>
    static Finding Junk()
    {
        var size = JsonSerializer.SerializeToElement(Cleaner.Scan()).EnumerateArray()
            .Where(e => e.GetProperty("def").GetBoolean()).Sum(e => e.GetProperty("size").GetInt64());
        return new("junk", size > 3L << 30 ? 10 : size > 1L << 30 ? 5 : 0, size);
    }

    static Finding Points()
    {
        var count = ((System.Collections.ICollection)RestorePoints.List()).Count;
        return new("points", count == 0 ? 5 : 0, count);
    }

    static Finding Restart()
    {
        bool Exists(string path) { using var k = Registry.LocalMachine.OpenSubKey(path); return k != null; }
        var pending = Exists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")
                   || Exists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        return new("restart", pending ? 5 : 0, 0);
    }
}

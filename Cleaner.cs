using System.Runtime.InteropServices;

namespace Tweakly;

public static class Cleaner
{
    [StructLayout(LayoutKind.Sequential)]
    struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

    record Target(string Id, string Name, string Desc, Func<IEnumerable<(string Dir, string Pattern)>> Paths, bool Default = true);

    static readonly string Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string PData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

    static IEnumerable<(string, string)> BrowserCache(string userData)
    {
        var root = Path.Combine(Local, userData);
        if (!Directory.Exists(root)) yield break;
        foreach (var prof in Directory.GetDirectories(root))
        {
            foreach (var sub in new[] { @"Cache\Cache_Data", "Code Cache", "GPUCache", @"Service Worker\CacheStorage" })
            {
                var p = Path.Combine(prof, sub);
                if (Directory.Exists(p)) yield return (p, "*");
            }
        }
        foreach (var sub in new[] { "ShaderCache", "GrShaderCache" })
        {
            var p = Path.Combine(root, sub);
            if (Directory.Exists(p)) yield return (p, "*");
        }
    }

    static readonly Target[] Targets =
    [
        new("usertemp", "Pliki tymczasowe", "Folder %TEMP% — pozostałości po instalatorach i programach", () => [(Path.GetTempPath(), "*")]),
        new("wintemp", "Pliki tymczasowe Windows", @"C:\Windows\Temp", () => [(Path.Combine(Win, "Temp"), "*")]),
        new("wu", "Pobrane aktualizacje", "Pamięć podręczna Windows Update — już zainstalowane pakiety", () => [(Path.Combine(Win, @"SoftwareDistribution\Download"), "*")]),
        new("thumbs", "Miniatury", "Pamięć podręczna miniatur Eksploratora (odbuduje się sama)", () => [(Path.Combine(Local, @"Microsoft\Windows\Explorer"), "thumbcache_*.db")]),
        new("dx", "Cache shaderów", "DirectX, NVIDIA i AMD — odbudują się automatycznie", () =>
            [(Path.Combine(Local, "D3DSCache"), "*"), (Path.Combine(Local, @"NVIDIA\DXCache"), "*"), (Path.Combine(Local, @"NVIDIA\GLCache"), "*"), (Path.Combine(Local, @"AMD\DxCache"), "*")]),
        new("dumps", "Raporty błędów", "Zrzuty awarii i archiwum raportów Windows", () =>
            [(Path.Combine(Local, "CrashDumps"), "*"), (Path.Combine(Win, "Minidump"), "*"),
             (Path.Combine(PData, @"Microsoft\Windows\WER\ReportArchive"), "*"), (Path.Combine(PData, @"Microsoft\Windows\WER\ReportQueue"), "*")]),
        new("logs", "Logi systemowe", "Stare dzienniki CBS i DISM", () => [(Path.Combine(Win, @"Logs\CBS"), "*.log"), (Path.Combine(Win, @"Logs\DISM"), "*.log")]),
        new("prefetch", "Prefetch", "Dane przyspieszające start programów — Windows odtworzy je", () => [(Path.Combine(Win, "Prefetch"), "*.pf")], false),
        new("chrome", "Google Chrome — cache", "Pamięć podręczna stron (bez haseł i historii)", () => BrowserCache(@"Google\Chrome\User Data")),
        new("edge", "Microsoft Edge — cache", "Pamięć podręczna stron (bez haseł i historii)", () => BrowserCache(@"Microsoft\Edge\User Data")),
        new("recycle", "Kosz", "Pliki przeniesione do Kosza — usunięte na stałe", () => [], false),
    ];

    static readonly EnumerationOptions Rec = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
    static readonly EnumerationOptions Flat = new() { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    static IEnumerable<FileInfo> Files(Target t)
    {
        foreach (var (dir, pat) in t.Paths())
        {
            if (!Directory.Exists(dir)) continue;
            IEnumerable<FileInfo> e;
            try { e = new DirectoryInfo(dir).EnumerateFiles(pat, pat == "*" ? Rec : Flat); } catch { continue; }
            using var en = e.GetEnumerator();
            while (true)
            {
                FileInfo f;
                try { if (!en.MoveNext()) break; f = en.Current; } catch { break; }
                yield return f;
            }
        }
    }

    public static object Bin()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        bool ok = SHQueryRecycleBin(null, ref info) == 0;
        return new { size = ok ? info.i64Size : 0, count = ok ? info.i64NumItems : 0 };
    }

    public static bool OpenBin()
    {
        System.Diagnostics.Process.Start("explorer.exe", "shell:RecycleBinFolder");
        return true;
    }

    public static object Scan()
    {
        var res = new object[Targets.Length];
        Parallel.For(0, Targets.Length, new ParallelOptions { MaxDegreeOfParallelism = 3 }, i =>
        {
            var t = Targets[i];
            long size = 0, count = 0;
            if (t.Id == "recycle")
            {
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                if (SHQueryRecycleBin(null, ref info) == 0) { size = info.i64Size; count = info.i64NumItems; }
            }
            else
            {
                foreach (var f in Files(t)) { try { size += f.Length; count++; } catch { } }
            }
            res[i] = new { id = t.Id, name = t.Name, desc = t.Desc, size, count, def = t.Default };
        });
        return res;
    }

    public static object Clean(string[] ids)
    {
        long freed = 0, files = 0, failed = 0;
        foreach (var t in Targets.Where(t => ids.Contains(t.Id)))
        {
            if (t.Id == "recycle")
            {
                var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                SHQueryRecycleBin(null, ref info);
                if (SHEmptyRecycleBin(IntPtr.Zero, null, 0x7) == 0) { freed += info.i64Size; files += info.i64NumItems; }
                continue;
            }
            foreach (var f in Files(t).ToList())
            {
                try
                {
                    long len = f.Length;
                    if (f.IsReadOnly) f.IsReadOnly = false;
                    f.Delete();
                    freed += len; files++;
                }
                catch { failed++; }
            }
            foreach (var (dir, pat) in t.Paths())
            {
                if (pat != "*" || !Directory.Exists(dir)) continue;
                try
                {
                    foreach (var d in Directory.EnumerateDirectories(dir, "*", Rec).OrderByDescending(x => x.Length))
                        try { Directory.Delete(d, false); } catch { }
                }
                catch { }
            }
        }
        return new { freed, files, failed };
    }
}

using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace Tweakly;

/// <summary>Ikony programów jako data URI (PNG). Wczytywane osobno, żeby lista pojawiała się od razu.</summary>
public static class AppIcons
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, IntPtr[] icons, uint[]? ids, uint count, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    const int Size = 48;

    /// <summary>Ikona z wartości w stylu „C:\app\app.exe,0” (DisplayIcon) lub ze ścieżki do .exe/.ico.</summary>
    public static string? FromFile(string spec)
    {
        try
        {
            spec = Environment.ExpandEnvironmentVariables(spec.Trim());
            int index = 0;
            var m = Regex.Match(spec, @"^(.*),\s*(-?\d+)$");
            if (m.Success) { spec = m.Groups[1].Value; int.TryParse(m.Groups[2].Value, out index); }
            spec = spec.Trim().Trim('"');
            // tylko pliki lokalne – bez ścieżek sieciowych
            if (!Path.IsPathFullyQualified(spec) || spec.StartsWith(@"\\") || !File.Exists(spec)) return null;

            var icons = new IntPtr[1];
            if (PrivateExtractIcons(spec, index, Size, Size, icons, null, 1, 0) is 0 or uint.MaxValue || icons[0] == IntPtr.Zero) return null;
            try
            {
                var src = Imaging.CreateBitmapSourceFromHIcon(icons[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                src.Freeze();
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(src));
                using var ms = new MemoryStream();
                enc.Save(ms);
                return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
            }
            finally { DestroyIcon(icons[0]); }
        }
        catch { return null; }
    }

    /// <summary>Logo aplikacji ze Sklepu na podstawie AppxManifest.xml.</summary>
    public static string? FromPackage(string dir)
    {
        try
        {
            var manifest = Path.Combine(dir, "AppxManifest.xml");
            if (dir.Length == 0 || !File.Exists(manifest)) return null;
            var all = XDocument.Load(manifest).Descendants().ToList();
            var names = all.Where(e => e.Name.LocalName == "VisualElements").Select(e => e.Attribute("Square44x44Logo")?.Value)
                .Concat(all.Where(e => e.Name.LocalName == "Logo").Select(e => (string?)e.Value));
            foreach (var rel in names)
            {
                if (string.IsNullOrWhiteSpace(rel)) continue;
                var full = Path.GetFullPath(Path.Combine(dir, rel));
                if (!full.StartsWith(dir.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                var folder = Path.GetDirectoryName(full)!;
                if (!Directory.Exists(folder)) continue;
                // pliki mają warianty: nazwa.targetsize-48.png, nazwa.scale-200.png itd.
                var best = Directory.EnumerateFiles(folder, Path.GetFileNameWithoutExtension(full) + "*.png")
                    .Where(f => !f.Contains("contrast-", StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length < 200_000)
                    .OrderByDescending(f => Score(Path.GetFileName(f))).FirstOrDefault();
                if (best != null) return "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(best));
            }
        }
        catch { }
        return null;
    }

    static int Score(string f)
    {
        f = f.ToLowerInvariant();
        if (f.Contains("targetsize-48")) return f.Contains("unplated") ? 6 : 5;
        if (f.Contains("scale-200")) return 4;
        if (f.Contains("scale-100")) return 3;
        return f.Contains("targetsize-") ? 1 : 2;
    }
}

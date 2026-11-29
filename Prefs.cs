using System.Text.Json;

namespace Tweakly;

/// <summary>Ustawienia aplikacji (język, motyw, animacje) w %LocalAppData%\Tweakly\settings.json.</summary>
public static class Prefs
{
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tweakly", "settings.json");

    static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["lang"] = ["en", "pl"],
        ["theme"] = ["system", "dark", "light"],
        ["anim"] = ["0", "1"],
    };

    static readonly object Gate = new();

    // przeniesienie ustawień z poprzednich nazw aplikacji
    static Prefs()
    {
        try
        {
            if (File.Exists(FilePath)) return;
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var old = new[] { "Voltix", "Iskra" }.Select(n => Path.Combine(local, n, "settings.json")).FirstOrDefault(File.Exists);
            if (old == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.Copy(old, FilePath);
        }
        catch { }
    }

    // "easy" to lista przełączników włączonych w Łatwej optymalizacji (do cofnięcia)
    // "navc" to zwinięte grupy menu
    // "tbw" to wpisane przez użytkownika limity zapisu dysków: nazwa=TB;nazwa=TB
    static bool Valid(string key, string value) => key == "tbw"
        ? value.Length <= 2000 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '=' or ';' or '.')
        : key is "easy" or "navc"
        ? value.Length <= 3000 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or ',' or '.')
        : Allowed.TryGetValue(key, out var v) && v.Contains(value);

    static Dictionary<string, string> Load()
    {
        try
        {
            var all = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath)) ?? new();
            // tylko znane wartości – plik trafia do strony HTML
            return all.Where(p => Valid(p.Key, p.Value))
                      .ToDictionary(p => p.Key, p => p.Value);
        }
        catch { return new(); }
    }

    public static string Json()
    {
        lock (Gate) return JsonSerializer.Serialize(Load());
    }

    public static bool Set(string key, string value)
    {
        if (!Valid(key, value)) return false;
        lock (Gate)
        {
            var d = Load();
            d[key] = value;
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(d));
        }
        return true;
    }
}

using System.Text.Json;

namespace Tweakly;

/// <summary>Popularne programy instalowane przez winget. Instalować można tylko pozycje z tej listy.</summary>
public static class AppStore
{
    record Pack(string Id, string Name, string Category, string Source = "winget", string? Also = null);

    static readonly Pack[] Catalog =
    [
        new("Google.Chrome", "Google Chrome", "browsers"),
        new("Mozilla.Firefox", "Mozilla Firefox", "browsers"),
        new("Zen-Team.Zen-Browser", "Zen Browser", "browsers"),
        new("Brave.Brave", "Brave", "browsers"),

        new("Valve.Steam", "Steam", "games"),
        new("EpicGames.EpicGamesLauncher", "Epic Games Launcher", "games"),

        new("Discord.Discord", "Discord", "chat"),
        new("Telegram.TelegramDesktop", "Telegram Desktop", "chat"),
        new("TeamSpeakSystems.TeamSpeakClient", "TeamSpeak 3 Client", "chat"),

        // zwykły instalator Spotify odmawia pracy z prawami administratora, dlatego wersja ze Sklepu
        new("9NCBCSZSJRSB", "Spotify", "media", "msstore", "Spotify.Spotify"),
        new("VideoLAN.VLC", "VLC media player", "media"),
        new("OBSProject.OBSStudio", "OBS Studio", "media"),

        new("7zip.7zip", "7-Zip", "tools"),
        new("RARLab.WinRAR", "WinRAR", "tools"),


        new("Guru3D.Afterburner", "MSI Afterburner", "hardware"),
        new("REALiX.HWiNFO", "HWiNFO", "hardware"),
        new("TechPowerUp.GPU-Z", "GPU-Z", "hardware"),
    ];

    /// <summary>Które z programów są już zainstalowane (według winget).</summary>
    static HashSet<string> Installed()
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tweakly");
        var file = Path.Combine(dir, $"winget-{Guid.NewGuid():N}.json");
        try
        {
            Directory.CreateDirectory(dir);
            Updates.Winget($"export -o \"{file}\"", 120_000);
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var source in doc.RootElement.GetProperty("Sources").EnumerateArray())
                foreach (var p in source.GetProperty("Packages").EnumerateArray())
                    found.Add(p.GetProperty("PackageIdentifier").GetString() ?? "");
        }
        catch (IOException) { }
        catch (JsonException) { }
        finally { try { File.Delete(file); } catch { } }
        return found;
    }

    public static object List()
    {
        var have = Installed();
        var listed = Uninstaller.Matcher();
        return Catalog.Select(p => new
        {
            id = p.Id, name = p.Name, category = p.Category,
            installed = have.Contains(p.Id) || p.Also != null && have.Contains(p.Also) || listed(p.Name)
        }).ToArray();
    }

    /// <summary>Ikona z zainstalowanego programu, a dla pozostałych wbudowana w aplikację.</summary>
    public static Dictionary<string, string> Icons()
    {
        var res = Uninstaller.IconsFor(Catalog.Select(p => (p.Id, p.Name)).ToList());
        foreach (var p in Catalog.Where(p => !res.ContainsKey(p.Id)))
            if (Bundled(p.Id) is { } icon) res[p.Id] = icon;
        return res;
    }

    static string? Bundled(string id)
    {
        var asm = typeof(AppStore).Assembly;
        foreach (var (ext, mime) in new[] { ("svg", "image/svg+xml"), ("png", "image/png"), ("ico", "image/x-icon") })
        {
            using var s = asm.GetManifestResourceStream($"appicon/{id}.{ext}");
            if (s == null) continue;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return $"data:{mime};base64," + Convert.ToBase64String(ms.ToArray());
        }
        return null;
    }

    public static bool Install(string id)
    {
        var p = Catalog.FirstOrDefault(x => x.Id == id) ?? throw new InvalidOperationException("Nie znaleziono programu");
        var r = Updates.Winget($"install --id {p.Id} -e --source {p.Source} --silent --accept-package-agreements", 1_800_000);
        if (r.Code != 0) throw new InvalidOperationException($"Instalacja nie powiodła się: {p.Name} (0x{r.Code:X8})");
        return true;
    }
}

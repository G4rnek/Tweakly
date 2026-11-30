using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Tweakly;

/// <summary>
/// Aktualizacja samej aplikacji z wydań na GitHubie. Sprawdzenie jest automatyczne,
/// instalacja tylko po kliknięciu. Pobrany plik musi mieć sumę SHA256 podaną przez GitHub.
/// </summary>
public static class SelfUpdate
{
    const string Latest = "https://api.github.com/repos/G4rnek/Tweakly/releases/latest";
    // adres pobierania budujemy sami; z odpowiedzi serwera bierzemy tylko numer wersji, rozmiar i sumę
    const string Download = "https://github.com/G4rnek/Tweakly/releases/download/";
    const string Asset = "Tweakly.exe";
    const long MaxSize = 300L << 20;

    record Release(Version Version, string Tag, long Size, string Sha256);

    static int installing, percent;

    static Version Current => Three(typeof(SelfUpdate).Assembly.GetName().Version!);

    // porównujemy trzy pierwsze liczby: 4.4.0 i 4.4.0.0 to ta sama wersja
    static Version Three(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    static HttpClient Client(TimeSpan timeout)
    {
        var http = new HttpClient { Timeout = timeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Tweakly");
        return http;
    }

    static Release Fetch()
    {
        try
        {
            using var http = Client(TimeSpan.FromSeconds(8));
            http.MaxResponseContentBufferSize = 1 << 20;
            using var doc = JsonDocument.Parse(http.GetStringAsync(Latest).GetAwaiter().GetResult());
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) throw new JsonException();
            long size = 0;
            var sha = "";
            foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                if (a.GetProperty("name").GetString() != Asset) continue;
                size = a.GetProperty("size").GetInt64();
                if (a.TryGetProperty("digest", out var d) && d.GetString() is { } s && s.StartsWith("sha256:", StringComparison.Ordinal))
                    sha = s[7..];
            }
            return new Release(Three(version), tag, size, sha);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidOperationException("Nie udało się sprawdzić aktualizacji");
        }
    }

    public static object Check()
    {
        var r = Fetch();
        return new { current = Current.ToString(), latest = r.Version.ToString(), newer = r.Version > Current };
    }

    public static int Progress() => Volatile.Read(ref percent);

    /// <summary>Pobiera nowy plik obok obecnego, sprawdza go, podmienia i uruchamia.</summary>
    public static bool Install()
    {
        if (Interlocked.Exchange(ref installing, 1) == 1) throw new InvalidOperationException("Aktualizacja już trwa");
        try
        {
            if (Api.Working > 0 || Repair.Busy) throw new InvalidOperationException("Poczekaj, aż skończy się bieżące zadanie");
            var r = Fetch();
            if (r.Version <= Current) throw new InvalidOperationException("Masz najnowszą wersję");
            if (r.Sha256.Length != 64 || r.Size <= 0 || r.Size > MaxSize)
                throw new InvalidOperationException("Wydanie nie ma pliku, który można bezpiecznie zainstalować");

            var exe = Environment.ProcessPath!;
            var fresh = exe + ".new";
            var old = exe + ".old";
            try
            {
                Fetch(r, fresh);
                if (Api.Working > 0 || Repair.Busy) throw new InvalidOperationException("Poczekaj, aż skończy się bieżące zadanie");
                Swap(r, exe, fresh, old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException or System.ComponentModel.Win32Exception)
            {
                throw new InvalidOperationException("Nie udało się zaktualizować aplikacji");
            }
            finally
            {
                try { File.Delete(fresh); } catch { }
            }
            return true;
        }
        finally
        {
            Volatile.Write(ref percent, 0);
            Volatile.Write(ref installing, 0);
        }
    }

    static void Fetch(Release r, string file)
    {
        using var http = Client(TimeSpan.FromMinutes(30));
        using var response = http.GetAsync(Download + Uri.EscapeDataString(r.Tag) + "/" + Asset, HttpCompletionOption.ResponseHeadersRead)
                                 .GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        using var from = response.Content.ReadAsStream();
        using var to = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[1 << 17];
        long done = 0;
        while (true)
        {
            // przerwane połączenie nie może zawiesić aktualizacji na zawsze
            using var stall = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var n = from.ReadAsync(buffer, stall.Token).AsTask().GetAwaiter().GetResult();
            if (n == 0) break;
            done += n;
            if (done > r.Size) break;
            to.Write(buffer, 0, n);
            Volatile.Write(ref percent, (int)(done * 100 / r.Size));
        }
        if (done != r.Size) throw new IOException();
    }

    static void Swap(Release r, string exe, string fresh, string old)
    {
        // po zmianie nazwy działającego pliku robimy tylko to, co konieczne, i kończymy proces
        File.Delete(old);
        File.Move(exe, old);
        try
        {
            File.Move(fresh, exe);
            // plik sprawdzamy już na miejscu i trzymamy otwarty, żeby nikt go nie podmienił przed startem
            using var locked = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!Convert.ToHexString(SHA256.HashData(locked)).Equals(r.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Pobrany plik jest uszkodzony");
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false })!.Dispose();
        }
        catch
        {
            // przywracamy działającą wersję
            File.Move(old, exe, true);
            throw;
        }
        new Thread(() => { Thread.Sleep(700); Environment.Exit(0); }).Start();
    }

    /// <summary>Po aktualizacji usuwa poprzedni plik (stary proces może jeszcze chwilę działać).</summary>
    public static void CleanUp() => Task.Run(async () =>
    {
        var exe = Environment.ProcessPath!;
        for (var i = 0; i < 10; i++)
        {
            try { File.Delete(exe + ".old"); File.Delete(exe + ".new"); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(1000); }
        }
    });
}

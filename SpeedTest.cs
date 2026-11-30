using System.Diagnostics;
using System.Net.Http;

namespace Tweakly;

/// <summary>
/// Test prędkości internetu na serwerach Cloudflare. Rusza tylko po kliknięciu.
/// Pobrane dane są od razu odrzucane, wysyłane to same zera.
/// </summary>
public static class SpeedTest
{
    const string Server = "https://speed.cloudflare.com/";
    const double Seconds = 9, Warmup = 1.5;
    const int Streams = 4;
    // limity zużycia danych
    internal static long DownLimit = 300L << 20, UpLimit = 100L << 20;

    static readonly object Gate = new();
    static bool running;
    static string phase = "", error = "";
    static double now;
    static double? ping, down, up;

    public static bool Start()
    {
        lock (Gate)
        {
            if (running) return false;
            running = true; phase = "ping"; error = ""; now = 0; ping = down = up = null;
        }
        Task.Run(async () =>
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Tweakly");
                var p = await Ping(http);
                lock (Gate) { ping = p; phase = "down"; }
                var d = await Measure(DownLimit, (count, stop) => Receive(http, count, stop));
                lock (Gate) { down = d; now = 0; phase = "up"; }
                var u = await Measure(UpLimit, (count, stop) => Send(http, count, stop));
                lock (Gate) up = u;
            }
            catch { lock (Gate) error = "Test się nie udał. Sprawdź połączenie i spróbuj za chwilę."; }
            finally { lock (Gate) { running = false; phase = "done"; } }
        });
        return true;
    }

    public static object Status()
    {
        lock (Gate) return new { running, phase, error, now, ping, down, up };
    }

    static async Task<double> Ping(HttpClient http)
    {
        var times = new List<double>();
        for (var i = 0; i < 7; i++)
        {
            var sw = Stopwatch.StartNew();
            using var r = await http.GetAsync(Server + "__down?bytes=0");
            r.EnsureSuccessStatusCode();
            if (i > 0) times.Add(sw.Elapsed.TotalMilliseconds); // pierwsze zapytanie zawiera nawiązanie połączenia
        }
        times.Sort();
        return Math.Round(times[times.Count / 2]);
    }

    /// <summary>Kilka równoległych strumieni przez parę sekund; wynik w Mb/s bez fazy rozpędzania.</summary>
    static async Task<double> Measure(long limit, Func<Action<long>, CancellationToken, Task> transfer)
    {
        long total = 0;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(Seconds));
        var sw = Stopwatch.StartNew();
        void Count(long n) { if (Interlocked.Add(ref total, n) >= limit) stop.Cancel(); }

        var workers = Enumerable.Range(0, Streams).Select(_ => Task.Run(async () =>
        {
            try { while (!stop.IsCancellationRequested) await transfer(Count, stop.Token); }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is HttpRequestException or IOException) { }
        })).ToArray();

        long base0 = 0;
        double from = 0;
        var all = Task.WhenAll(workers);
        while (!all.IsCompleted)
        {
            await Task.WhenAny(all, Task.Delay(200));
            var t = sw.Elapsed.TotalSeconds;
            var bytes = Interlocked.Read(ref total);
            if (from == 0 && t >= Warmup) { from = t; base0 = bytes; }
            var speed = from > 0 && t - from > 0.3 ? Mbps(bytes - base0, t - from) : Mbps(bytes, t);
            lock (Gate) now = speed;
        }
        await all;
        if (total == 0) throw new HttpRequestException();
        var end = sw.Elapsed.TotalSeconds;
        // przy szybkim łączu limit danych może skończyć test jeszcze w fazie rozpędzania
        return from > 0 && end - from > 0.5 ? Mbps(total - base0, end - from) : Mbps(total, end);
    }

    static double Mbps(long bytes, double seconds) => seconds <= 0 ? 0 : Math.Round(bytes * 8 / seconds / 1e6, 1);

    static async Task Receive(HttpClient http, Action<long> count, CancellationToken stop)
    {
        using var r = await http.GetAsync(Server + "__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, stop);
        r.EnsureSuccessStatusCode();
        await using var s = await r.Content.ReadAsStreamAsync(stop);
        var buffer = new byte[1 << 16];
        int n;
        while ((n = await s.ReadAsync(buffer, stop)) > 0) count(n);
    }

    static async Task Send(HttpClient http, Action<long> count, CancellationToken stop)
    {
        using var body = new ByteArrayContent(new byte[1 << 20]);
        using var r = await http.PostAsync(Server + "__up", body, stop);
        r.EnsureSuccessStatusCode();
        count(1 << 20);
    }
}

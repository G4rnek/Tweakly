using System.Diagnostics;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Tweakly;

static class PowerShellRun
{
    public static (int Code, string Out) Run(string script, int timeout = 60_000) =>
        Sys.Run("powershell", "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(
            "$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " + script)), timeout);
}

/// <summary>Narzędzia sieciowe: adaptery, ping, serwery DNS.</summary>
public static class Network
{
    static readonly Dictionary<string, string[]> Dns = new()
    {
        ["cloudflare"] = ["1.1.1.1", "1.0.0.1", "2606:4700:4700::1111", "2606:4700:4700::1001"],
        ["google"] = ["8.8.8.8", "8.8.4.4", "2001:4860:4860::8888", "2001:4860:4860::8844"],
        ["quad9"] = ["9.9.9.9", "149.112.112.112", "2620:fe::fe", "2620:fe::9"],
    };

    static IEnumerable<NetworkInterface> Active() => NetworkInterface.GetAllNetworkInterfaces().Where(n =>
        n.OperationalStatus == OperationalStatus.Up &&
        n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) &&
        n.GetIPProperties().GatewayAddresses.Count > 0);

    public static object Info() => Active().Select(n =>
    {
        var p = n.GetIPProperties();
        var dns = p.DnsAddresses.Select(a => a.ToString()).Where(a => !a.StartsWith("fec0")).ToArray();
        return new
        {
            name = n.Name,
            adapter = n.Description,
            ip = string.Join(", ", p.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address)),
            gateway = string.Join(", ", p.GatewayAddresses.Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork)),
            dns = string.Join(", ", dns),
            preset = Dns.FirstOrDefault(d => dns.Contains(d.Value[0])).Key ?? ""
        };
    }).ToArray();

    public static object PingHost(string host)
    {
        host = host.Trim();
        if (host.Length > 200 || Uri.CheckHostName(host) == UriHostNameType.Unknown) throw new InvalidOperationException("Nieprawidłowy adres");
        var times = new List<long>();
        const int count = 5;
        using var ping = new Ping();
        for (int i = 0; i < count; i++)
        {
            try
            {
                var r = ping.Send(host, 1500);
                if (r.Status == IPStatus.Success) times.Add(r.RoundtripTime);
            }
            catch (PingException) { }
            if (i < count - 1) Thread.Sleep(200);
        }
        return new
        {
            host,
            avg = times.Count > 0 ? Math.Round(times.Average()) : -1,
            min = times.Count > 0 ? times.Min() : -1,
            max = times.Count > 0 ? times.Max() : -1,
            loss = 100 * (count - times.Count) / count
        };
    }

    /// <summary>"auto" przywraca DNS z routera; inne wartości to gotowe zestawy.</summary>
    public static string SetDns(string preset)
    {
        string change;
        if (preset == "auto") change = "-ResetServerAddresses";
        else if (Dns.TryGetValue(preset, out var list)) change = "-ServerAddresses " + string.Join(",", list.Select(a => $"'{a}'"));
        else throw new InvalidOperationException("Nieznane polecenie");
        var ids = Active().Select(n => n.GetIPProperties().GetIPv4Properties()?.Index).Where(i => i != null).ToList();
        if (ids.Count == 0) throw new InvalidOperationException("Brak aktywnego połączenia");
        var script = "$ErrorActionPreference='Stop'; " + string.Join("; ", ids.Select(i => $"Set-DnsClientServerAddress -InterfaceIndex {i} {change}")) + "; Clear-DnsClientCache";
        if (PowerShellRun.Run(script).Code != 0) throw new InvalidOperationException("System nie zaakceptował zmiany");
        return "Zmieniono serwery DNS";
    }

    public static string Reset()
    {
        var a = Sys.Run("netsh", "winsock reset", 60_000);
        var b = Sys.Run("netsh", "int ip reset", 60_000);
        Sys.Run("ipconfig", "/flushdns", 30_000);
        if (a.Code != 0 && b.Code != 0) throw new InvalidOperationException("System nie zaakceptował zmiany");
        return "Zresetowano sieć — uruchom komputer ponownie";
    }
}

/// <summary>Wbudowane narzędzia naprawcze Windows, uruchamiane w tle (jedno naraz).</summary>
public static class Repair
{
    static readonly Dictionary<string, (string Exe, string Args)> Tools = new()
    {
        ["sfc"] = ("sfc.exe", "/scannow"),
        ["check"] = ("Dism.exe", "/Online /Cleanup-Image /CheckHealth"),
        ["scan"] = ("Dism.exe", "/Online /Cleanup-Image /ScanHealth"),
        ["restore"] = ("Dism.exe", "/Online /Cleanup-Image /RestoreHealth"),
        ["chkdsk"] = ("chkdsk.exe", "%SystemDrive% /scan"),
        ["cleanup"] = ("Dism.exe", "/Online /Cleanup-Image /StartComponentCleanup"),
    };

    static readonly object Gate = new();
    static readonly List<string> lines = new();
    static string tool = "", current = "";
    static bool running;
    static int code;
    static DateTime started, ended;

    public static bool Start(string id)
    {
        if (!Tools.TryGetValue(id, out var t)) throw new InvalidOperationException("Nieznane polecenie");
        lock (Gate)
        {
            if (running) throw new InvalidOperationException("Inne narzędzie jeszcze działa");
            running = true; tool = id; current = ""; lines.Clear(); started = DateTime.UtcNow;
        }
        Task.Run(() =>
        {
            int result = -1;
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, t.Exe), Environment.ExpandEnvironmentVariables(t.Args))
                {
                    RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
                    // sfc wypisuje UTF-16, pozostałe narzędzia stronę kodową konsoli
                    StandardOutputEncoding = id == "sfc" ? Encoding.Unicode : Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)
                };
                using var p = Process.Start(psi)!;
                var sb = new StringBuilder();
                var buf = new char[256];
                int n;
                while ((n = p.StandardOutput.Read(buf, 0, buf.Length)) > 0)
                    lock (Gate)
                    {
                        foreach (var c in buf.AsSpan(0, n))
                        {
                            if (c is '\r' or '\n')
                            {
                                // linie postępu nadpisują się, więc trzymamy tylko ostatnią
                                if (sb.ToString().Trim() is { Length: > 0 } line)
                                {
                                    if (line.Contains('%') && lines.Count > 0 && lines[^1].Contains('%')) lines[^1] = line;
                                    else lines.Add(line);
                                    if (lines.Count > 60) lines.RemoveAt(0);
                                }
                                sb.Clear();
                            }
                            else if (c != '\0') sb.Append(c);
                        }
                        current = sb.ToString().Trim();
                    }
                p.WaitForExit();
                result = p.ExitCode;
            }
            catch (Exception ex) { lock (Gate) lines.Add(ex.Message); }
            finally { lock (Gate) { code = result; running = false; ended = DateTime.UtcNow; } }
        });
        return true;
    }

    public static bool Busy { get { lock (Gate) return running; } }

    public static object Status()
    {
        lock (Gate)
            return new
            {
                tool, running, code,
                seconds = tool.Length == 0 ? 0 : (int)((running ? DateTime.UtcNow : ended) - started).TotalSeconds,
                output = string.Join('\n', current.Length > 0 && running ? lines.Append(current) : lines)
            };
    }
}

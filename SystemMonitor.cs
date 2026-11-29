using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Tweakly;

/// <summary>Lekki odczyt podzespołów: WinAPI + liczniki wydajności, bez WMI.</summary>
public sealed class SystemMonitor : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct FILETIME { public uint lo, hi; public readonly ulong V => ((ulong)hi << 32) | lo; }
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

    [StructLayout(LayoutKind.Sequential)]
    sealed class MEMSTATUS
    {
        public uint dwLength = (uint)Marshal.SizeOf<MEMSTATUS>();
        public uint load; public ulong totalPhys, availPhys, totalPage, availPage, totalVirt, availVirt, availExt;
    }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx([In, Out] MEMSTATUS m);
    [DllImport("kernel32.dll")] static extern bool GetLogicalProcessorInformation(IntPtr buf, ref uint len);

    ulong pIdle, pTotal;
    readonly PerformanceCounter? perf, diskIdle, diskRead, diskWrite;
    readonly PerformanceCounterCategory? gpuCat, gpuMemCat;
    Dictionary<string, CounterSample> gpuPrev = new();

    NetworkInterface[] nics = [];
    DateTime nicsT = DateTime.MinValue, netT, wifiT = DateTime.MinValue, drivesT = DateTime.MinValue;
    long netRx = -1, netTx = -1;
    string? ssid; int signal = -1; volatile bool wifiBusy;
    object[] drives = [];
    DateTime gpuT = DateTime.MinValue;
    double gpuLast;
    volatile bool gpuBusy;
    long vramLast;
    readonly Temps temps = new();

    static double baseMhz;

    public SystemMonitor()
    {
        perf = Try(() => new PerformanceCounter("Processor Information", "% Processor Performance", "_Total"));
        diskIdle = Try(() => new PerformanceCounter("PhysicalDisk", "% Idle Time", "_Total"));
        diskRead = Try(() => new PerformanceCounter("PhysicalDisk", "Disk Read Bytes/sec", "_Total"));
        diskWrite = Try(() => new PerformanceCounter("PhysicalDisk", "Disk Write Bytes/sec", "_Total"));
        gpuCat = Try(() => PerformanceCounterCategory.Exists("GPU Engine") ? new PerformanceCounterCategory("GPU Engine") : null);
        gpuMemCat = Try(() => PerformanceCounterCategory.Exists("GPU Adapter Memory") ? new PerformanceCounterCategory("GPU Adapter Memory") : null);
        foreach (var c in new[] { perf, diskIdle, diskRead, diskWrite }) Try(() => c?.NextValue());
        if (baseMhz == 0) baseMhz = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0")?.GetValue("~MHz") is int m ? m : 0;
    }

    static T? Try<T>(Func<T?> f) { try { return f(); } catch { return default; } }

    public object Sample()
    {
        var now = DateTime.UtcNow;

        // CPU
        double cpu = 0;
        if (GetSystemTimes(out var i, out var k, out var u))
        {
            ulong idle = i.V, total = k.V + u.V;
            if (pTotal != 0 && total > pTotal) cpu = Math.Clamp(100.0 * (1 - (double)(idle - pIdle) / (total - pTotal)), 0, 100);
            pIdle = idle; pTotal = total;
        }
        double mhz = baseMhz;
        var pp = Try(() => perf?.NextValue() ?? 0f);
        if (pp > 1) mhz = baseMhz * pp / 100.0;

        // RAM
        var ms = new MEMSTATUS();
        GlobalMemoryStatusEx(ms);
        ulong used = ms.totalPhys - ms.availPhys;

        // GPU
        // liczniki GPU są kosztowne (setki instancji): czytamy co 2 s w tle,
        // żeby nie opóźniać próbki – nierówny rytm psułby płynność wykresów
        if (!gpuBusy && (now - gpuT).TotalSeconds >= 1.8)
        {
            gpuT = now; gpuBusy = true;
            Task.Run(() =>
            {
                try
                {
                    gpuLast = Try(GpuUsage);
                    vramLast = Try(() =>
                    {
                        if (gpuMemCat == null) return 0L;
                        var col = gpuMemCat.ReadCategory()["Dedicated Usage"];
                        long max = 0;
                        if (col != null) foreach (InstanceData d in col.Values) max = Math.Max(max, d.RawValue);
                        return max;
                    });
                }
                finally { gpuBusy = false; }
            });
        }
        double gpu = gpuLast;
        long vramUsed = vramLast;

        // Dyski
        double idleD = Try(() => diskIdle?.NextValue() ?? 100f);
        double active = Math.Clamp(100 - idleD, 0, 100);
        double rd = Try(() => diskRead?.NextValue() ?? 0f), wr = Try(() => diskWrite?.NextValue() ?? 0f);
        if ((now - drivesT).TotalSeconds > 5)
        {
            drivesT = now;
            drives = DriveInfo.GetDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .Select(d => (object)new { name = d.Name.TrimEnd('\\'), label = Try(() => d.VolumeLabel) ?? "", total = d.TotalSize, free = d.TotalFreeSpace, fs = d.DriveFormat })
                .ToArray();
        }

        // Sieć
        if ((now - nicsT).TotalSeconds > 10)
        {
            nicsT = now;
            nics = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .ToArray();
            netRx = -1;
        }
        long rx = 0, tx = 0;
        foreach (var n in nics) { try { var st = n.GetIPStatistics(); rx += st.BytesReceived; tx += st.BytesSent; } catch { } }
        double secs = Math.Max(0.2, (now - netT).TotalSeconds);
        double down = netRx < 0 ? 0 : Math.Max(0, (rx - netRx) / secs), up = netTx < 0 ? 0 : Math.Max(0, (tx - netTx) / secs);
        netRx = rx; netTx = tx; netT = now;
        var wifiNic = nics.FirstOrDefault(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
        var mainNic = wifiNic ?? nics.FirstOrDefault(n => n.GetIPProperties().GatewayAddresses.Count > 0);

        if (wifiNic != null && !wifiBusy && (now - wifiT).TotalSeconds > 5)
        {
            wifiT = now; wifiBusy = true;
            Task.Run(ReadWifi);
        }
        else if (wifiNic == null) { ssid = null; signal = -1; }

        return new
        {
            cpu = new { usage = Math.Round(cpu, 1), mhz = Math.Round(mhz) },
            ram = new { used, total = ms.totalPhys, pct = Math.Round(100.0 * used / ms.totalPhys, 1), commit = ms.totalPage - ms.availPage },
            gpu = new { usage = Math.Round(gpu, 1), vramUsed },
            disk = new { active = Math.Round(active, 1), read = rd, write = wr, drives },
            net = new
            {
                down, up, ssid, signal,
                wifi = wifiNic != null,
                adapter = mainNic?.Description ?? "",
                speed = mainNic?.Speed ?? 0
            },
            temps = Try(temps.Read),
            uptime = Environment.TickCount64 / 1000
        };
    }

    double GpuUsage()
    {
        if (gpuCat == null) return -1;
        var col = gpuCat.ReadCategory()["Utilization Percentage"];
        if (col == null) return -1;
        var sums = new Dictionary<string, double>();
        var next = new Dictionary<string, CounterSample>(col.Count);
        foreach (InstanceData d in col.Values)
        {
            var name = d.InstanceName; var s = d.Sample;
            next[name] = s;
            if (gpuPrev.TryGetValue(name, out var p))
            {
                var v = CounterSample.Calculate(p, s);
                int li = name.IndexOf("luid_", StringComparison.Ordinal);
                var key = li >= 0 ? name[li..] : name;
                sums[key] = sums.GetValueOrDefault(key) + v;
            }
        }
        gpuPrev = next;
        return sums.Count == 0 ? 0 : Math.Clamp(sums.Values.Max(), 0, 100);
    }

    void ReadWifi()
    {
        try
        {
            var psi = new ProcessStartInfo(Sys.Full("netsh"), "wlan show interfaces")
            { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(3000);
            string? s = null; int sig = -1;
            foreach (var raw in output.Split('\n'))
            {
                var line = raw.Trim();
                int c = line.IndexOf(':');
                if (c < 0) continue;
                var key = line[..c].Trim(); var val = line[(c + 1)..].Trim();
                if (key == "SSID") s = val;
                else if (val.EndsWith('%') && int.TryParse(val.TrimEnd('%').Trim(), out var v)) sig = v;
            }
            ssid = s; signal = sig;
        }
        catch { }
        finally { wifiBusy = false; }
    }

    public static object StaticInfo()
    {
        var cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
        string cpu = (cpuKey?.GetValue("ProcessorNameString") as string ?? "Procesor").Trim();
        while (cpu.Contains("  ")) cpu = cpu.Replace("  ", " ");
        int mhz = cpuKey?.GetValue("~MHz") is int m ? m : 0;

        var (gname, vram) = GpuInfo();
        var cv = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        string prod = cv?.GetValue("ProductName") as string ?? "Windows";
        int.TryParse(cv?.GetValue("CurrentBuild") as string, out var build);
        if (build >= 22000) prod = prod.Replace("Windows 10", "Windows 11");
        string disp = cv?.GetValue("DisplayVersion") as string ?? "";

        var ms = new MEMSTATUS(); GlobalMemoryStatusEx(ms);
        return new
        {
            cpu = new { name = cpu, threads = Environment.ProcessorCount, cores = PhysicalCores(), mhz },
            gpu = new { name = gname, vram },
            ramTotal = ms.totalPhys,
            os = $"{prod} {disp}".Trim(),
            build,
            machine = Environment.MachineName,
            user = Environment.UserName
        };
    }

    static (string, long) GpuInfo()
    {
        string best = "Karta graficzna"; long bestMem = -1;
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls == null) return (best, 0);
            foreach (var sub in cls.GetSubKeyNames())
            {
                if (sub.Length != 4 || !sub.All(char.IsDigit)) continue;
                try
                {
                    using var k = cls.OpenSubKey(sub);
                    var desc = k?.GetValue("DriverDesc") as string;
                    if (desc == null || desc.Contains("Basic Display", StringComparison.OrdinalIgnoreCase)) continue;
                    long mem = k!.GetValue("HardwareInformation.qwMemorySize") switch
                    {
                        long l => l,
                        _ => k.GetValue("HardwareInformation.MemorySize") switch
                        {
                            int i => (uint)i,
                            byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0),
                            _ => 0
                        }
                    };
                    if (mem > bestMem) { bestMem = mem; best = desc; }
                }
                catch { }
            }
        }
        catch { }
        return (best, Math.Max(0, bestMem));
    }

    static int PhysicalCores()
    {
        uint len = 0;
        GetLogicalProcessorInformation(IntPtr.Zero, ref len);
        if (len == 0) return 0;
        var buf = Marshal.AllocHGlobal((int)len);
        try
        {
            if (!GetLogicalProcessorInformation(buf, ref len)) return 0;
            int size = IntPtr.Size == 8 ? 32 : 24, n = 0;
            for (int off = 0; off + size <= len; off += size)
                if (Marshal.ReadInt32(buf, off + IntPtr.Size) == 0) n++;
            return n;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public void Dispose()
    {
        temps.Dispose();
        perf?.Dispose(); diskIdle?.Dispose(); diskRead?.Dispose(); diskWrite?.Dispose();
    }
}

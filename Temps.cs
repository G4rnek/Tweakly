using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace Tweakly;

/// <summary>
/// Temperatury przez LibreHardwareMonitor.
/// GPU (NVAPI/ADL) i dyski (SMART) działają od razu z prawami administratora.
/// CPU wymaga sterownika PawnIO (https://pawnio.eu) – bez niego wartość jest null.
/// </summary>
public sealed class Temps : IDisposable
{
    Computer? pc;
    volatile bool ready;
    DateTime cpuGpuT = DateTime.MinValue, diskT = DateTime.MinValue;
    double? cpu, gpu;
    object? disk;
    readonly Lazy<string?> system = new(DiskSmart.SystemDiskName);

    public static bool PawnIO =>
        Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO") != null;

    public Temps()
    {
        Task.Run(() =>
        {
            try
            {
                var c = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsStorageEnabled = true };
                c.Open();
                pc = c; ready = true;
            }
            catch { }
        });
    }

    static double? R(float? v) => v is > 0 and < 150 ? Math.Round(v.Value, 1) : null;

    static IEnumerable<ISensor> TempSensors(IHardware h) =>
        h.Sensors.Concat(h.SubHardware.SelectMany(s => s.Sensors))
         .Where(s => s.SensorType == SensorType.Temperature && s.Value is > 0 and < 150);

    public object? Read()
    {
        if (!ready || pc == null) return null;
        var now = DateTime.UtcNow;
        bool fast = (now - cpuGpuT).TotalSeconds >= 2, slow = (now - diskT).TotalSeconds >= 10;

        if (fast)
        {
            cpuGpuT = now;
            double? c = null, g = null;
            foreach (var h in pc.Hardware)
            {
                bool isGpu = h.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;
                if (h.HardwareType != HardwareType.Cpu && !isGpu) continue;
                try { h.Update(); foreach (var s in h.SubHardware) s.Update(); } catch { continue; }
                var ts = TempSensors(h).ToList();
                if (ts.Count == 0) continue;
                if (h.HardwareType == HardwareType.Cpu)
                {
                    var s = ts.FirstOrDefault(x => x.Name.Contains("Tctl") || x.Name.Contains("Package"))
                            ?? ts.MaxBy(x => x.Value);
                    c ??= R(s?.Value);
                }
                else if (g == null || h.HardwareType != HardwareType.GpuIntel)
                {
                    g = R((ts.FirstOrDefault(x => x.Name == "GPU Core") ?? ts[0]).Value);
                }
            }
            cpu = c; gpu = g;
        }

        if (slow)
        {
            diskT = now;
            disk = null;
            // tylko dysk z Windowsem
            var drives = pc.Hardware.Where(h => h.HardwareType == HardwareType.Storage).ToList();
            var main = drives.FirstOrDefault(h => Same(h.Name, system.Value)) ?? (drives.Count == 1 ? drives[0] : null);
            if (main != null)
            {
                try
                {
                    main.Update();
                    if (TempSensors(main).FirstOrDefault() is { } s) disk = new { name = main.Name, temp = R(s.Value) };
                }
                catch { }
            }
        }

        return new { cpu, gpu, disk, pawnio = PawnIO };
    }

    // nazwy z Windows i z biblioteki różnią się czasem spacjami albo nazwą producenta
    static bool Same(string a, string? b)
    {
        static string N(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        if (b == null) return false;
        string x = N(a), y = N(b);
        return x.Length > 0 && y.Length > 0 && (x.Contains(y) || y.Contains(x));
    }

    public void Dispose()
    {
        try { pc?.Close(); } catch { }
    }
}

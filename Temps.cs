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
    double? cpu, gpu, gpuHot;
    List<object> disks = new();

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
            double? c = null, g = null, gh = null;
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
                    gh = R(ts.FirstOrDefault(x => x.Name.Contains("Hot Spot"))?.Value);
                }
            }
            cpu = c; gpu = g; gpuHot = gh;
        }

        if (slow)
        {
            diskT = now;
            var list = new List<object>();
            foreach (var h in pc.Hardware.Where(h => h.HardwareType == HardwareType.Storage))
            {
                try { h.Update(); } catch { continue; }
                var t = TempSensors(h).FirstOrDefault();
                if (t != null) list.Add(new { name = h.Name, temp = R(t.Value) });
            }
            disks = list;
        }

        return new { cpu, gpu, gpuHot, disks, pawnio = PawnIO };
    }

    public void Dispose()
    {
        try { pc?.Close(); } catch { }
    }
}

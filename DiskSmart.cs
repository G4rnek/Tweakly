using System.Runtime.InteropServices;
using System.Text;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32.SafeHandles;

namespace Tweakly;

/// <summary>
/// Dane dysków prosto z urządzenia. Tylko odczyt.
/// NVMe: dziennik SMART/Health przez IOCTL. SATA: czujniki LibreHardwareMonitor (wymaga administratora).
/// </summary>
public static class DiskSmart
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[]? input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);

    const uint QueryProperty = 0x002D1400, GeometryEx = 0x000700A0;
    const int BusSata = 11, BusNvme = 17, BusUsb = 7;

    public sealed class Disk
    {
        public string Name { get; set; } = "";
        public string Type { get; set; } = "";
        public string Bus { get; set; } = "";
        public long Size { get; set; }
        public double? Temp { get; set; }
        public double? Used { get; set; }          // zużycie w % według dysku
        public double? Spare { get; set; }
        public double? Hours { get; set; }
        public double? Written { get; set; }       // bajty
        public double? Read { get; set; }
        public double? Cycles { get; set; }
        public double? UnsafeShutdowns { get; set; }
        public double? Errors { get; set; }
        public bool Warning { get; set; }
    }

    static byte[]? Query(SafeFileHandle h, int propertyId, int outputSize, byte[]? extra = null)
    {
        var input = new byte[8 + (extra?.Length ?? 4)];
        BitConverter.GetBytes(propertyId).CopyTo(input, 0);
        extra?.CopyTo(input, 8);
        var output = new byte[outputSize];
        return DeviceIoControl(h, QueryProperty, input, input.Length, output, output.Length, out _, IntPtr.Zero) ? output : null;
    }

    static string Text(byte[] data, int offsetAt)
    {
        int off = BitConverter.ToInt32(data, offsetAt);
        if (off <= 0 || off >= data.Length) return "";
        int end = Array.IndexOf(data, (byte)0, off);
        return Encoding.ASCII.GetString(data, off, (end < 0 ? data.Length : end) - off).Trim();
    }

    // liczniki NVMe mają 128 bitów
    static double Counter(byte[] d, int at) => BitConverter.ToUInt64(d, at) + BitConverter.ToUInt64(d, at + 8) * 18446744073709551616.0;

    static bool ReadNvme(SafeFileHandle h, Disk disk)
    {
        // STORAGE_PROTOCOL_SPECIFIC_DATA: protokół NVMe, strona dziennika 0x02, 512 bajtów
        var spec = new byte[40 + 512];
        int[] fields = [3, 2, 2, 0, 40, 512];
        for (int i = 0; i < fields.Length; i++) BitConverter.GetBytes(fields[i]).CopyTo(spec, i * 4);
        foreach (var property in new[] { 50, 49 })
        {
            var o = Query(h, property, 8 + 40 + 512, spec);
            if (o == null) continue;
            var log = o.AsSpan(48, 512).ToArray();
            int kelvin = BitConverter.ToUInt16(log, 1);
            if (kelvin == 0 && Counter(log, 128) == 0) continue;
            disk.Warning = log[0] != 0;
            disk.Temp = kelvin is > 200 and < 450 ? kelvin - 273 : null;
            disk.Spare = log[3];
            disk.Used = log[5];
            disk.Read = Counter(log, 32) * 512000;
            disk.Written = Counter(log, 48) * 512000;
            disk.Cycles = Counter(log, 112);
            disk.Hours = Counter(log, 128);
            disk.UnsafeShutdowns = Counter(log, 144);
            disk.Errors = Counter(log, 160);
            return true;
        }
        return false;
    }

    /// <summary>Uzupełnia dyski SATA/USB czujnikami z biblioteki.</summary>
    static void FromSensors(List<Disk> missing)
    {
        if (missing.Count == 0) return;
        var pc = new Computer { IsStorageEnabled = true };
        try
        {
            pc.Open();
            foreach (var hw in pc.Hardware)
            {
                var disk = missing.FirstOrDefault(d => hw.Name.Contains(d.Name, StringComparison.OrdinalIgnoreCase) || d.Name.Contains(hw.Name, StringComparison.OrdinalIgnoreCase));
                if (disk == null) continue;
                hw.Update();
                foreach (var s in hw.Sensors)
                {
                    if (s.Value is not { } v) continue;
                    var n = s.Name;
                    if (s.SensorType == SensorType.Temperature && v is > 0 and < 120) disk.Temp ??= Math.Round(v);
                    else if (n.Contains("Written", StringComparison.OrdinalIgnoreCase) && s.SensorType == SensorType.Data) disk.Written ??= v * 1073741824.0;
                    else if (n.Contains("Data Read", StringComparison.OrdinalIgnoreCase) && s.SensorType == SensorType.Data) disk.Read ??= v * 1073741824.0;
                    else if (n.Contains("Power On Hours", StringComparison.OrdinalIgnoreCase)) disk.Hours ??= v;
                    else if (n.Contains("Power Cycle", StringComparison.OrdinalIgnoreCase) || n.Contains("Power On Count", StringComparison.OrdinalIgnoreCase)) disk.Cycles ??= v;
                    else if (n.Contains("Remaining Life", StringComparison.OrdinalIgnoreCase) || n.Equals("Life", StringComparison.OrdinalIgnoreCase)) disk.Used ??= Math.Clamp(100 - v, 0, 100);
                    else if (n.Contains("Percentage Used", StringComparison.OrdinalIgnoreCase)) disk.Used ??= v;
                }
            }
        }
        catch { }
        finally { try { pc.Close(); } catch { } }
    }

    /// <summary>Otwiera w przeglądarce wyszukiwanie limitu TBW dla modelu.</summary>
    public static bool SearchTbw(string model)
    {
        model = new string(model.Where(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '-' or '_' or '.').ToArray()).Trim();
        if (model.Length is 0 or > 80) throw new InvalidOperationException("Nie znaleziono dysku");
        Web.Open("https://www.google.com/search?q=" + Uri.EscapeDataString(model + " TBW endurance"));
        return true;
    }

    /// <summary>Model dysku fizycznego, na którym jest zainstalowany Windows.</summary>
    public static string? SystemDiskName()
    {
        var letter = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
        using var volume = CreateFile($@"\\.\{letter}", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        var number = new byte[12];
        // IOCTL_STORAGE_GET_DEVICE_NUMBER: numer dysku fizycznego dla woluminu
        if (volume.IsInvalid || !DeviceIoControl(volume, 0x2D1080, null, 0, number, number.Length, out _, IntPtr.Zero)) return null;
        using var h = CreateFile($@"\\.\PhysicalDrive{BitConverter.ToInt32(number, 4)}", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        var desc = h.IsInvalid ? null : Query(h, 0, 1024);
        return desc == null ? null : $"{Text(desc, 12)} {Text(desc, 16)}".Trim();
    }

    public static List<Disk> Read()
    {
        var list = new List<Disk>();
        var missing = new List<Disk>();
        for (int i = 0; i < 16; i++)
        {
            // dostęp 0: wystarcza do zapytań o właściwości, nie pozwala nic zapisać
            using var h = CreateFile($@"\\.\PhysicalDrive{i}", 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) continue;
            var desc = Query(h, 0, 1024);
            if (desc == null) continue;
            int bus = BitConverter.ToInt32(desc, 28);
            var disk = new Disk
            {
                Name = $"{Text(desc, 12)} {Text(desc, 16)}".Trim(),
                Bus = bus == BusNvme ? "NVMe" : bus == BusSata ? "SATA" : bus == BusUsb ? "USB" : ""
            };
            var geometry = new byte[256];
            if (DeviceIoControl(h, GeometryEx, null, 0, geometry, geometry.Length, out _, IntPtr.Zero)) disk.Size = BitConverter.ToInt64(geometry, 24);
            var seek = Query(h, 7, 16);
            disk.Type = bus == BusNvme ? "SSD" : seek != null ? seek[8] != 0 ? "HDD" : "SSD" : "";
            if (disk.Size == 0) continue;
            list.Add(disk);
            if (!(bus == BusNvme && ReadNvme(h, disk))) missing.Add(disk);
        }
        FromSensors(missing);
        return list;
    }
}

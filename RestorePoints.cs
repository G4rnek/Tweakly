using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Tweakly;

/// <summary>Punkty przywracania systemu: lista, tworzenie i usuwanie (wymaga administratora).</summary>
public static class RestorePoints
{
    [DllImport("srclient.dll")] static extern int SRRemoveRestorePoint(int sequenceNumber);

    static (int Code, string Out) Ps(string script, int timeout) =>
        Sys.Run("powershell", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " +
            Convert.ToBase64String(Encoding.Unicode.GetBytes("$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " + script)), timeout);

    public static object List()
    {
        var r = Ps("$ErrorActionPreference='Stop'; ConvertTo-Json -Compress @(Get-ComputerRestorePoint | Select-Object SequenceNumber,Description,CreationTime)", 60_000);
        int start = r.Out.IndexOf('['), end = r.Out.LastIndexOf(']');
        if (r.Code != 0 || start < 0 || end < start) throw new InvalidOperationException("Nie udało się odczytać punktów przywracania");
        using var doc = JsonDocument.Parse(r.Out[start..(end + 1)]);
        return doc.RootElement.EnumerateArray().Select(e =>
        {
            // format WMI: 20261128183000.000000-000 (czas UTC)
            var raw = e.GetProperty("CreationTime").GetString() ?? "";
            long time = raw.Length >= 14 && DateTime.TryParseExact(raw[..14], "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t)
                ? new DateTimeOffset(t).ToUnixTimeMilliseconds() : 0;
            return new { id = e.GetProperty("SequenceNumber").GetInt32(), name = e.GetProperty("Description").GetString() ?? "", time };
        }).OrderByDescending(x => x.id).ToArray();
    }

    public static string Create(string? name)
    {
        name = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length == 0) name = "Tweakly";
        if (name.Length > 60) name = name[..60];
        // Windows domyślnie pozwala na jeden punkt na 24 h – znosimy ten limit
        using (var k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore", true))
            k.SetValue("SystemRestorePointCreationFrequency", 0, RegistryValueKind.DWord);
        // apostrofy (także typograficzne) trzeba w PowerShellu podwoić
        var quoted = System.Text.RegularExpressions.Regex.Replace(name, "['‘’‚‛]", "$0$0");
        var r = Ps("$ErrorActionPreference='Stop'; Enable-ComputerRestore -Drive \"$env:SystemDrive\\\"; " +
                   $"Checkpoint-Computer -Description '{quoted}' -RestorePointType MODIFY_SETTINGS", 300_000);
        if (r.Code != 0) throw new InvalidOperationException("Nie udało się utworzyć punktu");
        return "Utworzono punkt przywracania";
    }

    public static bool Delete(int id)
    {
        if (SRRemoveRestorePoint(id) != 0) throw new InvalidOperationException("Nie udało się usunąć punktu");
        return true;
    }
}

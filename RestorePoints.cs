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

    /// <summary>Windows domyślnie pozwala na jeden punkt na 24 h – znosimy ten limit.</summary>
    static void AllowFrequent()
    {
        using var k = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore", true);
        k.SetValue("SystemRestorePointCreationFrequency", 0, RegistryValueKind.DWord);
    }

    public static string Create(string? name)
    {
        name = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length == 0) name = "Tweakly";
        if (name.Length > 60) name = name[..60];
        AllowFrequent();
        // apostrofy (także typograficzne) trzeba w PowerShellu podwoić
        var quoted = System.Text.RegularExpressions.Regex.Replace(name, "['‘’‚‛]", "$0$0");
        var r = Ps("$ErrorActionPreference='Stop'; Enable-ComputerRestore -Drive \"$env:SystemDrive\\\"; " +
                   $"Checkpoint-Computer -Description '{quoted}' -RestorePointType MODIFY_SETTINGS", 300_000);
        if (r.Code != 0) throw new InvalidOperationException("Nie udało się utworzyć punktu");
        return "Utworzono punkt przywracania";
    }

    // ───────────────────── automatyczne tworzenie ─────────────────────

    const string TaskName = "Tweakly Restore Point";

    public static object Auto()
    {
        var r = Ps("$t = Get-ScheduledTask -TaskPath '\\' -TaskName '" + TaskName + "' -ErrorAction SilentlyContinue; " +
                   "$auto = if (-not $t -or $t.State -eq 'Disabled') { 'off' } elseif ($t.Triggers[0].CimClass.CimClassName -eq 'MSFT_TaskWeeklyTrigger') { 'weekly' } else { 'daily' }; " +
                   @"$w = Get-ScheduledTask -TaskPath '\Microsoft\Windows\SystemRestore\' -TaskName 'SR' -ErrorAction SilentlyContinue; " +
                   "$windows = if ($w) { [bool]($w.State -ne 'Disabled') } else { $null }; " +
                   @"$p = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore' -ErrorAction SilentlyContinue).RPSessionInterval; " +
                   "ConvertTo-Json -Compress @{ auto = $auto; windows = $windows; protection = [bool]($p -ge 1) }", 60_000);
        int start = r.Out.IndexOf('{'), end = r.Out.LastIndexOf('}');
        if (r.Code != 0 || start < 0 || end < start) throw new InvalidOperationException("Nie udało się wczytać");
        using var doc = JsonDocument.Parse(r.Out[start..(end + 1)]);
        return doc.RootElement.Clone();
    }

    /// <summary>Zadanie w Harmonogramie: tylko systemowy PowerShell, żadnych plików użytkownika.</summary>
    public static object SetAuto(string frequency)
    {
        string script;
        if (frequency == "off")
            script = "$ErrorActionPreference='Stop'; if (Get-ScheduledTask -TaskPath '\\' -TaskName '" + TaskName + "' -ErrorAction SilentlyContinue) " +
                     "{ Unregister-ScheduledTask -TaskPath '\\' -TaskName '" + TaskName + "' -Confirm:$false }";
        else if (frequency is "daily" or "weekly")
        {
            AllowFrequent();
            var trigger = frequency == "daily" ? "-Daily -At '12:00'" : "-Weekly -DaysOfWeek Monday -At '12:00'";
            var shell = Sys.Full("powershell").Replace("'", "''");
            script = "$ErrorActionPreference='Stop'; Enable-ComputerRestore -Drive \"$env:SystemDrive\\\"; " +
                     $"$a = New-ScheduledTaskAction -Execute '{shell}' -Argument '-NoProfile -NonInteractive -Command \"Checkpoint-Computer -Description ''Tweakly auto'' -RestorePointType MODIFY_SETTINGS\"'; " +
                     $"$t = New-ScheduledTaskTrigger {trigger}; " +
                     "$u = New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -LogonType ServiceAccount -RunLevel Highest; " +
                     "$s = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 30); " +
                     $"Register-ScheduledTask -TaskName '{TaskName}' -Action $a -Trigger $t -Principal $u -Settings $s -Force | Out-Null";
        }
        else throw new InvalidOperationException("Nieznane polecenie");
        if (Ps(script, 120_000).Code != 0) throw new InvalidOperationException("Nie udało się zmienić harmonogramu");
        return Auto();
    }

    public static object SetWindows(bool on)
    {
        var verb = on ? "Enable" : "Disable";
        var r = Ps("$ErrorActionPreference='Stop'; " + verb + @"-ScheduledTask -TaskPath '\Microsoft\Windows\SystemRestore\' -TaskName 'SR' | Out-Null", 60_000);
        if (r.Code != 0) throw new InvalidOperationException("Nie udało się zmienić harmonogramu");
        return Auto();
    }

    public static bool Delete(int id)
    {
        if (SRRemoveRestorePoint(id) != 0) throw new InvalidOperationException("Nie udało się usunąć punktu");
        return true;
    }
}

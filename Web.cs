using System.Diagnostics;
using System.Reflection;

namespace Tweakly;

/// <summary>Otwieranie stron w domyślnej przeglądarce.</summary>
public static class Web
{
    /// <summary>
    /// Prosi powłokę pulpitu (działającą bez praw administratora) o otwarcie adresu,
    /// dzięki czemu przeglądarka nie dziedziczy uprawnień Tweakly.
    /// </summary>
    public static void Open(string url)
    {
        if (!url.StartsWith("https://", StringComparison.Ordinal)) throw new InvalidOperationException("Nieznane polecenie");
        try { ThroughDesktop(url); }
        catch
        {
            // gdy nie ma powłoki pulpitu (np. Eksplorator jest zamknięty)
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }

    public static bool OpenAuthor()
    {
        Open("https://github.com/G4rnek");
        return true;
    }

    internal static void ThroughDesktop(string url)
    {
        // ShellWindows -> okno pulpitu -> Document.Application.ShellExecute
        var windows = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"), true)!)!;
        var byRef = new ParameterModifier(5);
        byRef[0] = byRef[1] = byRef[3] = true;
        object?[] args = [0, null, 8 /* SWC_DESKTOP */, 0, 1 /* SWFO_NEEDDISPATCH */];
        var desktop = windows.GetType().InvokeMember("FindWindowSW", BindingFlags.InvokeMethod, null, windows, args, [byRef], null, null)
                      ?? throw new InvalidOperationException("Brak powłoki pulpitu");
        static object Get(object o, string name) => o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null)!;
        var shell = Get(Get(desktop, "Document"), "Application");
        shell.GetType().InvokeMember("ShellExecute", BindingFlags.InvokeMethod, null, shell, [url]);
    }
}

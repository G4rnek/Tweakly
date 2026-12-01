using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

// funkcje Windows ładujemy wyłącznie z System32, nigdy z folderu aplikacji
[assembly: System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]

namespace Tweakly;

public static class Program
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process, uint code);

    /// <summary>
    /// Kończy proces od razu. Zwykłe zamykanie .NET w jednoplikowej aplikacji WPF potrafi się wysypać
    /// (DllNotFoundException przy zwalnianiu bibliotek C++). Ustawienia są już wtedy zapisane.
    /// </summary>
    public static void Quit() => TerminateProcess(GetCurrentProcess(), 0);

    [STAThread]
    public static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        SelfUpdate.CleanUp();
        app.Run(new MainWindow());
        Quit();
    }
}

public sealed class MainWindow : Window
{
    readonly WebView2 web = new();
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly Temps temps = new();
    bool busy, ready;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public MainWindow()
    {
        Title = "Tweakly";
        var wa = SystemParameters.WorkArea;
        Width = Math.Min(1340, wa.Width * 0.96); Height = Math.Min(730, wa.Height * 0.96);
        MinWidth = Math.Min(1180, Width); MinHeight = Math.Min(640, Height);
        // wyśrodkowanie na ekranie głównym (obszar bez paska zadań)
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = wa.Left + Math.Max(0, (wa.Width - Width) / 2);
        Top = wa.Top + Math.Max(0, (wa.Height - Height) / 2);
        Background = new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x24));
        web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x26, 0x26, 0x24);
        Content = web;
        // własny pasek tytułu rysowany w HTML; WindowChrome zostawia zmianę rozmiaru i przyciąganie do krawędzi
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(6), UseAeroCaptionButtons = false,
            GlassFrameThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(0)
        });
        FitEdges();
        try
        {
            using var ico = typeof(MainWindow).Assembly.GetManifestResourceStream("Tweakly.ico")!;
            Icon = System.Windows.Media.Imaging.BitmapFrame.Create(ico, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        }
        catch { }

        SourceInitialized += (_, _) => ApplyTitleBar(true);
        Loaded += async (_, _) => await InitAsync();
        StateChanged += (_, _) => { FitEdges(); OnStateChanged(); };
        timer.Tick += async (_, _) => await TickAsync();
        Closed += (_, _) => { timer.Stop(); temps.Dispose(); };
    }

    /// <summary>Margines przy krawędziach: uchwyt do zmiany rozmiaru, a po maksymalizacji kompensacja ramki.</summary>
    void FitEdges()
    {
        var b = SystemParameters.WindowResizeBorderThickness;
        web.Margin = WindowState == WindowState.Maximized
            ? new Thickness(b.Left + 4, b.Top + 4, b.Right + 4, b.Bottom + 4)
            : new Thickness(4);
    }

    void ApplyTitleBar(bool dark)
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero) return;
        int d = dark ? 1 : 0;
        DwmSetWindowAttribute(h, 20, ref d, 4);                 // immersive dark mode
        int cap = dark ? 0x001D1E1F : 0x00EDF4F5;               // COLORREF 0x00BBGGRR (sidebar color)
        DwmSetWindowAttribute(h, 35, ref cap, 4);
        int txt = dark ? 0x00EEF4F5 : 0x00131414;
        DwmSetWindowAttribute(h, 36, ref txt, 4);
        Background = dark ? new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x24))
                          : new SolidColorBrush(Color.FromRgb(0xFA, 0xF9, 0xF5));
    }

    static bool HasWebView2()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch { return false; }
    }

    /// <summary>Czcionki wbudowane w exe, wstawiane do strony jako data URI (nic nie pobieramy z sieci).</summary>
    static string Fonts()
    {
        var asm = typeof(MainWindow).Assembly;
        using var css = new StreamReader(asm.GetManifestResourceStream("fonts.css")!);
        return System.Text.RegularExpressions.Regex.Replace(css.ReadToEnd(), @"FONT:([\w.\-]+)", m =>
        {
            using var s = asm.GetManifestResourceStream(m.Groups[1].Value)!;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return "data:font/woff2;base64," + Convert.ToBase64String(ms.ToArray());
        });
    }

    async Task InitAsync()
    {
        try
        {
            if (!HasWebView2())
            {
                var answer = MessageBox.Show(
                    "Tweakly needs Microsoft Edge WebView2 Runtime, which is missing on this PC.\nTweakly wymaga Microsoft Edge WebView2 Runtime, którego brakuje na tym komputerze.\n\nOpen the Microsoft download? / Otworzyć pobieranie od Microsoftu?",
                    "Tweakly", MessageBoxButton.YesNo, MessageBoxImage.Information);
                if (answer == MessageBoxResult.Yes)
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://go.microsoft.com/fwlink/p/?LinkId=2124703") { UseShellExecute = true });
                Close();
                return;
            }
            var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tweakly", "WebView2");
            var opts = new CoreWebView2EnvironmentOptions(
                "--disable-background-networking --disable-component-update --disable-sync " +
                "--renderer-process-limit=1 --js-flags=--max-old-space-size=64 " +
                "--disable-features=msSmartScreenProtection,msEdgeShoppingAssistant,Translate");
            var env = await CoreWebView2Environment.CreateAsync(null, dataDir, opts);
            await web.EnsureCoreWebView2Async(env);

            var s = web.CoreWebView2.Settings;
            s.AreDefaultContextMenusEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsNonClientRegionSupportEnabled = true; // CSS app-region: drag
            s.IsZoomControlEnabled = false;
            s.IsPasswordAutosaveEnabled = false;
            s.IsGeneralAutofillEnabled = false;
#if !DEBUG
            s.AreDevToolsEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
#endif
            web.CoreWebView2.WebMessageReceived += OnMessage;
            web.CoreWebView2.NavigationCompleted += (_, _) => { ready = true; timer.Start(); };

            using var st = typeof(MainWindow).Assembly.GetManifestResourceStream("index.html")!;
            using var r = new StreamReader(st);
            web.NavigateToString(r.ReadToEnd().Replace("/*FONTS*/", Fonts()).Replace("/*SETTINGS*/null", Prefs.Json()));
        }
        catch (Exception ex)
        {
            MessageBox.Show("Could not start WebView2.\n\n" + ex.Message,"Tweakly", MessageBoxButton.OK, MessageBoxImage.Error);
            Close();
        }
    }

    void OnStateChanged()
    {
        if (web.CoreWebView2 == null) return;
        if (WindowState == WindowState.Minimized)
        {
            timer.Stop();
            try { web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low; } catch { }
        }
        else
        {
            try { web.CoreWebView2.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal; } catch { }
            if (ready) timer.Start();
        }
    }

    async Task TickAsync()
    {
        if (busy || !ready) return;
        busy = true;
        try
        {
            var s = await Task.Run(() => new { temps = temps.Read() });
            Post(new { type = "stats", data = s });
        }
        catch { }
        finally { busy = false; }
    }

    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    void Post(object o)
    {
        try { web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(o, Json)); } catch { }
    }

    async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        int id = 0;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var root = doc.RootElement;
            id = root.GetProperty("id").GetInt32();
            var cmd = root.GetProperty("cmd").GetString() ?? "";
            var args = root.TryGetProperty("args", out var a) ? a.Clone() : default;

            if (cmd == "window")
            {
                switch (args.GetString())
                {
                    case "min": SystemCommands.MinimizeWindow(this); break;
                    case "max":
                        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
                        else SystemCommands.MaximizeWindow(this);
                        break;
                    case "close": Close(); return;
                }
                Post(new { type = "reply", id, result = true });
                return;
            }

            if (cmd == "theme")
            {
                ApplyTitleBar(args.ValueKind == JsonValueKind.True);
                Post(new { type = "reply", id, result = true });
                return;
            }
            var result = await Task.Run(() => Api.Run(cmd, args));
            Post(new { type = "reply", id, result });
        }
        catch (Exception ex)
        {
            Post(new { type = "reply", id, error = ex.Message });
        }
    }
}

public static class Api
{
    static string S(JsonElement a, string p) => a.GetProperty(p).GetString()!;
    static bool B(JsonElement a, string p) => a.GetProperty(p).GetBoolean();

    // zadania zmieniające system; w ich trakcie aplikacja nie może się zrestartować
    static readonly HashSet<string> Long =
        ["clean", "binEmpty", "action", "setTweak", "setStartup", "removeStartup", "setDns", "netReset", "storeInstall",
         "update", "uninstall", "removeLeftovers", "pointCreate", "pointDelete", "autoPointsSet", "winPoints"];
    static int working;
    public static int Working => Volatile.Read(ref working);

    public static object? Run(string cmd, JsonElement a)
    {
        if (!Long.Contains(cmd)) return Handle(cmd, a);
        Interlocked.Increment(ref working);
        try { return Handle(cmd, a); }
        finally { Interlocked.Decrement(ref working); }
    }

    static object? Handle(string cmd, JsonElement a) => cmd switch
    {
        "info" => new { user = Environment.UserName },
        "checkUpdate" => SelfUpdate.Check(),
        "health" => Health.Check(),
        "speedStart" => SpeedTest.Start(),
        "speedStatus" => SpeedTest.Status(),
        "openAuthor" => Web.OpenAuthor(),
        "selfInstall" => SelfUpdate.Install(),
        "selfProgress" => SelfUpdate.Progress(),
        "scan" => Cleaner.Scan(),
        "clean" => Cleaner.Clean(a.EnumerateArray().Select(x => x.GetString()!).ToArray()),
        "tweaks" => Tweaks.List(),
        "setTweak" => Tweaks.Set(S(a, "id"), B(a, "on")),
        "startup" => Startup.List(),
        "startupIcons" => Startup.Icons(),
        "netInfo" => Network.Info(),
        "ping" => Network.PingHost(a.GetString()!),
        "setDns" => Network.SetDns(a.GetString()!),
        "netReset" => Network.Reset(),
        "repairStart" => Repair.Start(a.GetString()!),
        "repairStatus" => Repair.Status(),
        "points" => RestorePoints.List(),
        "diskHealth" => DiskSmart.Read(),
        "tbwSearch" => DiskSmart.SearchTbw(a.GetString()!),
        "store" => AppStore.List(),
        "storeIcons" => AppStore.Icons(),
        "storeInstall" => AppStore.Install(a.GetString()!),
        "updates" => Updates.List(),
        "updateIcons" => Updates.Icons(),
        "update" => Updates.Upgrade(a.GetString()!),
        "pointCreate" => RestorePoints.Create(a.GetString()),
        "autoPoints" => RestorePoints.Auto(),
        "autoPointsSet" => RestorePoints.SetAuto(a.GetString()!),
        "winPoints" => RestorePoints.SetWindows(a.GetBoolean()),
        "pointDelete" => RestorePoints.Delete(a.GetInt32()),
        "removeStartup" => Startup.Remove(a.GetString()!),
        "bin" => Cleaner.Bin(),
        "binOpen" => Cleaner.OpenBin(),
        "binEmpty" => Cleaner.Clean(["recycle"]),
        "setStartup" => Startup.Set(S(a, "id"), B(a, "on")),
        "action" => Actions.Run(a.GetString()!),
        "save" => Prefs.Set(S(a, "key"), S(a, "value")),
        "apps" => Uninstaller.List(),
        "appIcons" => Uninstaller.Icons(),
        "uninstall" => Uninstaller.Uninstall(S(a, "id"), B(a, "restore")),
        "appCheck" => Uninstaller.Check(S(a, "id")),
        "leftovers" => Uninstaller.Scan(S(a, "id")),
        "removeLeftovers" => Uninstaller.Delete(S(a, "id"), a.GetProperty("items").EnumerateArray().Select(x => x.GetInt32()).ToArray()),
        _ => throw new InvalidOperationException("Nieznane polecenie: " + cmd)
    };
}

using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Tweakly;

/// <summary>Stan dysków (SMART przez Windows) i analiza zajętego miejsca. Analiza tylko czyta.</summary>
public static class Disks
{
    public static object Health()
    {
        const string script = @"$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8
ConvertTo-Json -Compress @(Get-PhysicalDisk | ForEach-Object { $r = $null; try { $r = $_ | Get-StorageReliabilityCounter -ErrorAction Stop } catch {}
 [pscustomobject]@{ name=$_.FriendlyName; type=[string]$_.MediaType; bus=[string]$_.BusType; size=[long]$_.Size; health=[string]$_.HealthStatus
 temp=$r.Temperature; wear=$r.Wear; hours=$r.PowerOnHours; readErr=$r.ReadErrorsUncorrected; writeErr=$r.WriteErrorsUncorrected } })";
        var r = Sys.Run("powershell", "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)), 60_000);
        int a = r.Out.IndexOf('['), b = r.Out.LastIndexOf(']');
        if (a < 0 || b < a) throw new InvalidOperationException("Nie udało się odczytać stanu dysków");
        using var doc = JsonDocument.Parse(r.Out[a..(b + 1)]);
        return doc.RootElement.Clone();
    }

    public static object Drives() => DriveInfo.GetDrives()
        .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
        .Select(d => new { name = d.Name, total = d.TotalSize, free = d.TotalFreeSpace }).ToArray();

    sealed class Node
    {
        public int Id;
        public required string Name;
        public Node? Parent;
        public long Size;
        public bool Dir;
        public List<Node> Children = new();
        public string Path => Parent == null ? Name : System.IO.Path.Combine(Parent.Path, Name);
    }

    static readonly object Gate = new();
    static List<Node> nodes = new();
    static List<Node> biggest = new();

    const int KeepFiles = 20, KeepBig = 25;

    public static object Scan(string drive)
    {
        // tylko katalog główny istniejącego dysku
        if (!DriveInfo.GetDrives().Any(d => d.Name == drive && d.IsReady)) throw new InvalidOperationException("Nie znaleziono dysku");
        var root = new Node { Name = drive, Dir = true };
        var top = new PriorityQueue<Node, long>();
        Walk(root, new DirectoryInfo(drive), top, 0);
        lock (Gate)
        {
            nodes = new();
            Register(root);
            biggest = top.UnorderedItems.Select(x => x.Element).OrderByDescending(n => n.Size).ToList();
            foreach (var f in biggest.Where(f => f.Id == 0)) { f.Id = nodes.Count + 1; nodes.Add(f); }
        }
        return Show(1);
    }

    static void Register(Node n)
    {
        n.Id = nodes.Count + 1;
        nodes.Add(n);
        foreach (var c in n.Children) Register(c);
    }

    static void Walk(Node node, DirectoryInfo dir, PriorityQueue<Node, long> top, int depth)
    {
        var opt = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var files = new List<Node>();
        try
        {
            foreach (var e in dir.EnumerateFileSystemInfos("*", opt))
            {
                if (e is DirectoryInfo d)
                {
                    var child = new Node { Name = d.Name, Parent = node, Dir = true };
                    Walk(child, d, top, depth + 1);
                    node.Size += child.Size;
                    // małe i głęboko położone foldery pomijamy – oszczędność pamięci
                    if (depth < 3 || child.Size > 10 * 1048576) node.Children.Add(child);
                }
                else if (e is FileInfo f)
                {
                    long len; try { len = f.Length; } catch { continue; }
                    node.Size += len;
                    if (len < 1048576) continue;
                    var file = new Node { Name = f.Name, Parent = node, Size = len };
                    files.Add(file);
                    top.Enqueue(file, len);
                    if (top.Count > KeepBig) top.Dequeue();
                }
            }
        }
        catch { }
        node.Children.AddRange(files.OrderByDescending(f => f.Size).Take(KeepFiles));
    }

    static object Item(Node n) => new { id = n.Id, name = n.Name, path = n.Path, size = n.Size, dir = n.Dir };

    public static object Show(int id)
    {
        lock (Gate)
        {
            if (id < 1 || id > nodes.Count) throw new InvalidOperationException("Najpierw wykonaj skan");
            var n = nodes[id - 1];
            return new
            {
                id = n.Id, path = n.Path, size = n.Size, parent = n.Parent?.Id ?? 0,
                items = n.Children.OrderByDescending(c => c.Size).Take(40).Select(Item).ToArray(),
                big = biggest.Select(Item).ToArray()
            };
        }
    }

    public static bool Open(int id)
    {
        string path;
        lock (Gate)
        {
            if (id < 1 || id > nodes.Count) throw new InvalidOperationException("Najpierw wykonaj skan");
            path = nodes[id - 1].Path;
        }
        // zawsze tylko zaznaczamy w Eksploratorze – nic nie uruchamiamy
        Process.Start(Sys.Full("explorer.exe"), $"/select,\"{path}\"");
        return true;
    }
}

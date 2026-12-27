using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace TidyDeck.Services;

/// <summary>
/// What another program asks of TidyDeck with a second start of it ("--toggle"). The request is left as a file for the
/// TidyDeck that is running; without one there is nothing to do.
/// </summary>
internal static class Asked
{
    private static readonly string[] Known = ["--toggle"];
    /// <summary>One that waited longer than this is not wanted any more.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(2);
    private static FileSystemWatcher? _watcher;

    private static string Folder => Path.Combine(Paths.Data, "asked");

    public static bool Is(string[] args) => args.Length > 0 && Known.Contains(args[0], StringComparer.OrdinalIgnoreCase);

    public static void Leave(string[] args)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, DateTime.UtcNow.Ticks.ToString("x16") + "-" + Environment.ProcessId + ".json");
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(args));
            File.Move(path + ".tmp", path);
        }
        catch (Exception e) { Log.Write(e, "Request"); }
    }

    /// <summary>Does what was asked before now, and from now on.</summary>
    public static void Watch(Dispatcher ui, Action<string[]> act)
    {
        void Look()
        {
            foreach (var file in Directory.GetFiles(Folder, "*.json").Order(StringComparer.Ordinal))
            {
                try
                {
                    var old = DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > Fresh;
                    var args = JsonSerializer.Deserialize<string[]>(File.ReadAllText(file)) ?? [];
                    File.Delete(file);
                    if (!old && Is(args)) act(args);
                }
                catch (Exception e) { Log.Write(e, "Request"); }
            }
        }
        try
        {
            Directory.CreateDirectory(Folder);
            _watcher = new FileSystemWatcher(Folder, "*.json") { EnableRaisingEvents = true };
            _watcher.Renamed += (_, _) => ui.BeginInvoke(Look);
            ui.BeginInvoke(Look, DispatcherPriority.ApplicationIdle);
        }
        catch (Exception e) { Log.Write(e, "Request watcher"); }
    }
}

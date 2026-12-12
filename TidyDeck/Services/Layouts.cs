using Microsoft.Win32;

namespace TidyDeck.Services;

/// <summary>Saved arrangements (layouts.json): the user's named ones, TidyDeck's snapshots, and the last one per screen setup.</summary>
internal static class Layouts
{
    private static readonly JsonFile<LayoutSet> File = new("layouts.json");

    /// <summary>How many snapshots are kept (the newest).</summary>
    public const int KeepSnapshots = 20;

    public static List<Layout> Saved => File.Use(s => s.Saved.OrderByDescending(l => l.Time).Select(JsonFile<LayoutSet>.Clone).ToList());

    public static List<Layout> Snapshots => File.Use(s => s.Snapshots.OrderByDescending(l => l.Time).Select(JsonFile<LayoutSet>.Clone).ToList());


    public static List<string> DisplaySetups => File.Use(s => s.Displays.Keys.ToList());

    public static void Save(Layout layout) => File.Change(s => s.Saved.Add(JsonFile<LayoutSet>.Clone(layout)));

    public static void Rename(string id, string name) => File.Change(s =>
    {
        if (s.Saved.FirstOrDefault(l => l.Id == id) is { } l) l.Name = name;
    });

    public static void Delete(string id) => File.Change(s =>
    {
        s.Saved.RemoveAll(l => l.Id == id);
        s.Snapshots.RemoveAll(l => l.Id == id);
    });

    /// <summary>A snapshot (named by why it was taken); the oldest go past <see cref="KeepSnapshots"/>.</summary>
    public static void Snapshot(Layout layout, string why)
    {
        var copy = JsonFile<LayoutSet>.Clone(layout);
        copy.Name = why;
        copy.Id = Guid.NewGuid().ToString("N")[..10];
        copy.Time = DateTime.Now;
        File.Change(s =>
        {
            s.Snapshots.Add(copy);
            Prune(s.Snapshots, KeepSnapshots);
        });
    }

    /// <summary>Keeps the newest <paramref name="keep"/> layouts.</summary>
    public static void Prune(List<Layout> list, int keep)
    {
        if (list.Count <= keep) return;
        var old = list.OrderByDescending(l => l.Time).Skip(keep).ToHashSet();
        list.RemoveAll(old.Contains);
    }

    public static Layout? Find(string id) => File.Use(s => s.Saved.Concat(s.Snapshots).FirstOrDefault(l => l.Id == id) is { } l ? JsonFile<LayoutSet>.Clone(l) : null);

    /// <summary>Remembers the arrangement for the screen setup it was made on.</summary>
    public static void RememberDisplay(Layout layout) => File.Change(s => s.Displays[layout.Screens] = JsonFile<LayoutSet>.Clone(layout));

    public static Layout? ForDisplay(string signature) =>
        File.Use(s => s.Displays.TryGetValue(signature, out var l) ? JsonFile<LayoutSet>.Clone(l) : null);

    public static void ForgetDisplays() => File.Change(s => s.Displays.Clear());
}

/// <summary>Start with Windows: a value in the user's Run key (no admin needed).</summary>
internal static class Startup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "TidyDeck";

    public static bool On
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(Name) is string;
            }
            catch { return false; }
        }
    }

    public static void Set(bool on)
    {
        if (Paths.TestCopy) return;   // a test copy never touches the real start-up list
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (on) key.SetValue(Name, $"\"{Environment.ProcessPath}\" --tray");
            else key.DeleteValue(Name, false);
        }
        catch (Exception e) { Log.Write(e, "Start with Windows"); }
    }
}

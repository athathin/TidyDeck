using System.IO;
using System.Text.Json;

namespace TidyDeck.Services;

/// <summary>Where TidyDeck keeps its things: %AppData%\TidyDeck (TIDYDECK_DATA moves it, for a test copy).</summary>
internal static class Paths
{
    public static bool TestCopy => Environment.GetEnvironmentVariable("TIDYDECK_DATA") is { Length: > 0 };

    public static string Data
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("TIDYDECK_DATA") is { Length: > 0 } custom
                ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TidyDeck");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string Settings => Path.Combine(Data, "settings.json");
    public static string Boxes => Path.Combine(Data, "boxes.json");
    public static string ErrorLog => Path.Combine(Data, "error.log");

    /// <summary>"TidyDeck.exe --quit" and a second start leave these for the running TidyDeck.</summary>
    public static string QuitRequest => Path.Combine(Data, "quit.request");
    public static string ShowRequest => Path.Combine(Data, "show.request");

    /// <summary>
    /// Where desktop boxes keep their files: a folder per box ("%USERPROFILE%\TidyDeck\Apps"), next to the user's own folders like
    /// Documents. A test copy keeps them with its data.
    /// </summary>
    public static string Storage => TestCopy
        ? Path.Combine(Data, "Box folders")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "TidyDeck");

    /// <summary>A name Windows allows for a file or folder, made from any text (a box's title).</summary>
    public static string SafeName(string text)
    {
        var bad = Path.GetInvalidFileNameChars();
        var name = new string([.. text.Select(c => bad.Contains(c) ? '_' : c)]).Trim().TrimEnd('.');
        if (name.Length == 0) name = "Box";
        string[] reserved = ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "LPT1", "LPT2", "LPT3"];
        if (reserved.Contains(name.Split('.')[0], StringComparer.OrdinalIgnoreCase)) name = "_" + name;
        return name.Length > 80 ? name[..80].TrimEnd() : name;
    }

    /// <summary>A path in <paramref name="folder"/> for <paramref name="name"/> that isn't taken ("Name", "Name (2)", …).</summary>
    public static string Free(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var isFile = !name.StartsWith('.') && Path.HasExtension(name) && !Directory.Exists(path);
        var stem = isFile ? Path.GetFileNameWithoutExtension(name) : name;
        var ext = isFile ? Path.GetExtension(name) : "";
        for (var i = 2; ; i++)
        {
            path = Path.Combine(folder, $"{stem} ({i}){ext}");
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
        }
    }

    public static string UserDesktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    public static string PublicDesktop => Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

    public static string Downloads
    {
        get
        {
            try
            {
                if (Shell.Native.SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var path) == 0) return path;
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }

    /// <summary>True when the path is a file or folder straight on the desktop (the user's or the shared one).</summary>
    public static bool OnDesktop(string path)
    {
        var parent = Path.GetDirectoryName(path.TrimEnd('\\'));
        return parent is not null && (Same(parent, UserDesktop) || Same(parent, PublicDesktop));
    }

    public static bool Same(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}

/// <summary>error.log in the data folder (kept under 1 MB).</summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(Exception e, string where) => Write($"{where}: {e}");

    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                var file = Paths.ErrorLog;
                if (File.Exists(file) && new FileInfo(file).Length > 1_000_000) File.Delete(file);
                File.AppendAllText(file, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {text}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

/// <summary>TidyDeck's settings.</summary>
internal sealed class Settings
{
    public string Page { get; set; } = "boxes";
    public double Width { get; set; } = 1040;
    public double Height { get; set; } = 720;
    public bool Maximized { get; set; }
    public bool ToldAboutTray { get; set; }

    /// <summary>Set the first time TidyDeck runs (it then turns Start with Windows on, once).</summary>
    public bool Welcomed { get; set; }

    /// <summary>Double-click an empty part of the desktop to hide (and again to show) the boxes and icons.</summary>
    public bool DoubleClickHide { get; set; } = true;
    /// <summary>Hiding also hides the icons that aren't in a box (Windows' own "Show desktop icons").</summary>
    public bool HideLooseToo { get; set; } = true;
    /// <summary>Windows' desktop icons were switched off by TidyDeck (switched back on at exit, or at the next start after a crash).</summary>
    public bool IconsHiddenByUs { get; set; }

    /// <summary>The look of every box that has no color of its own.</summary>
    public string BoxColor { get; set; } = "#101218";
    public double BoxOpacity { get; set; } = 0.45;
    public int IconSize { get; set; } = 48;
    /// <summary>Boxes snap to the screen's edges and to each other while moved or resized.</summary>
    public bool Snap { get; set; } = true;
    /// <summary>A rolled-up box opens while the mouse is over its title.</summary>
    public bool PeekRolled { get; set; } = true;

    /// <summary>Once a week, look for leftover files and say so (nothing is binned without asking).</summary>
    public bool JunkReminder { get; set; } = true;
    public DateTime LastJunkCheck { get; set; }
    /// <summary>The clean-up also looks in Downloads (unfinished downloads, old installers, copies).</summary>
    public bool ScanDownloads { get; set; } = true;
    public int OldInstallerDays { get; set; } = 30;
    /// <summary>Files the user said aren't junk (full paths).</summary>
    public List<string> NotJunk { get; set; } = [];

    public DateTime LastDailySnapshot { get; set; }

    /// <summary>New files on the desktop go into a box by themselves after <see cref="AutoSortDelay"/> seconds.</summary>
    public bool AutoSort { get; set; }
    public int AutoSortDelay { get; set; } = 10;
    /// <summary>The user's own rules (checked first); without a match a file goes to the box named after its kind, if there is one.</summary>
    public List<AutoRule> AutoRules { get; set; } = [];

    /// <summary>Win+Shift+D brings the boxes over every window (and again, or Esc, puts them back).</summary>
    public bool FrontHotkey { get; set; } = true;
}

internal static class Store
{
    private static readonly object Gate = new();
    private static volatile Settings? _current;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The settings now (a new object after every change: keep a reference for one consistent read).</summary>
    public static Settings Current
    {
        get
        {
            if (_current is { } s) return s;
            lock (Gate) return _current ??= Load();
        }
    }

    public static event Action? Changed;

    private static Settings Load()
    {
        try
        {
            if (File.Exists(Paths.Settings))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(Paths.Settings)) ?? new Settings();
        }
        catch (Exception e) { Log.Write(e, "Settings"); }
        return new Settings();
    }

    /// <summary>Changes the settings and saves them.</summary>
    public static void Update(Action<Settings> change)
    {
        lock (Gate)
        {
            // a copy, so readers on other threads never see a half-made change
            var copy = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(Current, Json), Json) ?? new Settings();
            change(copy);
            try
            {
                var tmp = Paths.Settings + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(copy, Json));
                File.Move(tmp, Paths.Settings, true);
            }
            catch (Exception e) { Log.Write(e, "Save settings"); }
            _current = copy;
        }
        Changed?.Invoke();
    }
}

/// <summary>A JSON file in the data folder, read once and saved whole (atomically) after changes.</summary>
internal sealed class JsonFile<T>(string name) where T : class, new()
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();
    private T? _value;

    public string FilePath => Path.Combine(Paths.Data, name);

    /// <summary>Reads or changes the value under the file's lock; changes are saved.</summary>
    public TResult Use<TResult>(Func<T, TResult> work, bool save = false)
    {
        lock (_gate)
        {
            _value ??= Load();
            var result = work(_value);
            if (save) Save();
            return result;
        }
    }

    public void Change(Action<T> change) => Use(v => { change(v); return 0; }, save: true);

    public bool Exists => File.Exists(FilePath);

    private T Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<T>(File.ReadAllText(FilePath)) ?? new T();
        }
        catch (Exception e)
        {
            Log.Write(e, name);
            // keep the broken file for a look later instead of writing over it
            try { File.Copy(FilePath, FilePath + ".broken", true); } catch { }
        }
        return new T();
    }

    private void Save()
    {
        try
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_value, Json));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception e) { Log.Write(e, "Save " + name); }
    }

    /// <summary>A deep copy (through JSON), for handing out.</summary>
    public static TValue Clone<TValue>(TValue value) =>
        JsonSerializer.Deserialize<TValue>(JsonSerializer.Serialize(value, Json), Json)!;
}

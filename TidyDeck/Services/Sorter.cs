using System.IO;
using TidyDeck.Shell;

namespace TidyDeck.Services;

/// <summary>"Sort my desktop": which box each loose icon goes in, by what it is.</summary>
internal static class Sorter
{
    private static readonly HashSet<string> Apps = [".exe", ".lnk", ".url", ".appref-ms", ".msc", ".bat", ".cmd", ".ps1", ".website", ".pif"];
    private static readonly HashSet<string> Documents = [".pdf", ".doc", ".docx", ".rtf", ".odt", ".txt", ".md", ".xls", ".xlsx", ".csv", ".ods", ".ppt", ".pptx", ".odp", ".epub", ".pages", ".numbers", ".key", ".one", ".xps"];
    private static readonly HashSet<string> Media = [".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".tif", ".tiff", ".svg", ".ico", ".raw", ".psd",
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".mp3", ".flac", ".wav", ".m4a", ".ogg", ".opus", ".aac", ".m3u", ".m3u8"];
    private static readonly HashSet<string> Archives = [".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".bz2", ".xz", ".iso", ".cab", ".zst"];

    /// <summary>The kind of box an item belongs in.</summary>
    public static string Kind(ItemInfo item)
    {
        if (item.IsFolder) return "Folders";
        if (item.IsVirtual || Apps.Contains(item.Ext)) return "Apps";
        if (Documents.Contains(item.Ext)) return "Documents";
        if (Media.Contains(item.Ext)) return "Media";
        if (Archives.Contains(item.Ext)) return "Archives";
        return "Files";
    }

    /// <summary>A box's icons in its sort order ("manual" keeps the given order; the others put folders first).</summary>
    public static List<ItemInfo> Order(IEnumerable<ItemInfo> items, string sort)
    {
        var names = StringComparer.CurrentCultureIgnoreCase;
        return sort switch
        {
            "name" => [.. items.OrderByDescending(i => i.IsFolder).ThenBy(i => i.Display, names)],
            "type" => [.. items.OrderByDescending(i => i.IsFolder).ThenBy(i => i.IsVirtual ? "" : i.TypeName, names).ThenBy(i => i.Display, names)],
            "date" => [.. items.OrderByDescending(i => i.Modified).ThenBy(i => i.Display, names)],
            "size" => [.. items.OrderByDescending(i => i.IsFolder).ThenByDescending(i => i.Size).ThenBy(i => i.Display, names)],
            _ => [.. items]
        };
    }

    private static readonly string[] Kinds = ["Folders", "Apps", "Documents", "Media", "Archives", "Files"];

    /// <summary>
    /// The boxes to make (title, icons by name order): a kind with a single item joins "Files" (folders and apps always get their
    /// own), so the desktop doesn't fill up with one-icon boxes.
    /// </summary>
    public static List<(string Title, List<string> Names)> Plan(IReadOnlyList<ItemInfo> items)
    {
        var groups = items.GroupBy(Kind).ToDictionary(g => g.Key, g => g.OrderBy(i => i.Display, StringComparer.CurrentCultureIgnoreCase).Select(i => i.Name).ToList());
        foreach (var kind in new[] { "Documents", "Media", "Archives" })
        {
            if (!groups.TryGetValue(kind, out var list) || list.Count >= 2) continue;
            groups.Remove(kind);
            if (!groups.TryGetValue("Files", out var files)) groups["Files"] = files = [];
            files.AddRange(list);
        }
        if (groups.TryGetValue("Files", out var all))
        {
            var byName = items.ToDictionary(i => i.Name, i => i.Display, StringComparer.OrdinalIgnoreCase);
            all.Sort((a, b) => string.Compare(byName.GetValueOrDefault(a, a), byName.GetValueOrDefault(b, b), StringComparison.CurrentCultureIgnoreCase));
        }
        return [.. Kinds.Where(groups.ContainsKey).Select(k => (k, groups[k]))];
    }
}

/// <summary>Auto-sort's rules: which new desktop files it leaves alone, and the user's own name patterns.</summary>
internal static class AutoSorting
{
    private static readonly HashSet<string> Unfinished = [".tmp", ".temp", ".crdownload", ".part", ".partial", ".download", ".opdownload", ".!ut", ".!qb", ".aria2"];

    /// <summary>
    /// A file that's still being made or belongs to an open program (temp files, unfinished downloads, Office lock files), or one Explorer's
    /// "New" menu just made ("New folder", "New Text Document.txt": it's about to be renamed, and the rename brings it back here).
    /// </summary>
    public static bool StillBusy(string name) =>
        name.StartsWith("New ", StringComparison.OrdinalIgnoreCase) || name.StartsWith('~') || name.StartsWith('.') || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
        || Unfinished.Contains(Path.GetExtension(name).ToLowerInvariant());

    /// <summary>
    /// True when <paramref name="name"/> matches one of the patterns in <paramref name="pattern"/> (separated by ";" or ","): wildcards
    /// (* and ?) like Explorer's search, ".png" = that extension, a plain word = names containing it. Case doesn't matter.
    /// </summary>
    public static bool Matches(string name, string pattern)
    {
        foreach (var raw in pattern.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Contains('*') || raw.Contains('?'))
            {
                var regex = "^" + System.Text.RegularExpressions.Regex.Escape(raw).Replace("\\*", ".*").Replace("\\?", ".") + "$";
                if (System.Text.RegularExpressions.Regex.IsMatch(name, regex, System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return true;
            }
            else if (raw.StartsWith('.'))
            {
                if (name.EndsWith(raw, StringComparison.OrdinalIgnoreCase)) return true;
            }
            else if (name.Contains(raw, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}

/// <summary>Why moving a desktop item into a box could break something (other programs know it by its path), or null.</summary>
internal static class MoveRisk
{
    private static readonly string[] ProjectFiles = ["*.sln", "*.slnx", "*.csproj", "package.json", "pyproject.toml", "Cargo.toml", "go.mod", "build.gradle", "pom.xml", "CMakeLists.txt"];

    /// <summary>
    /// For a folder: a Python environment (it stops working when moved), a program running from it, or code projects inside it (scripts,
    /// tools and settings point at their paths). Looks a few levels deep only, so it's quick.
    /// </summary>
    public static string? Of(string path, IReadOnlyCollection<string>? running = null)
    {
        if (!Directory.Exists(path)) return null;
        try
        {
            if (File.Exists(Path.Combine(path, "pyvenv.cfg"))) return "a Python environment: it stops working when moved";
            var root = path.TrimEnd('\\') + "\\";
            if ((running ?? RunningPrograms()).Any(p => p.StartsWith(root, StringComparison.OrdinalIgnoreCase)))
                return "a program is running from it";
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, MaxRecursionDepth = 3, RecurseSubdirectories = true };
            var seen = 0;
            foreach (var dir in Directory.EnumerateDirectories(path, "*", options))
            {
                if (++seen > 4000) break;
                var name = Path.GetFileName(dir);
                if (name.Equals(".git", StringComparison.OrdinalIgnoreCase)) return "it holds code projects: tools and settings use their paths";
                if (File.Exists(Path.Combine(dir, "pyvenv.cfg"))) return "it holds a Python environment, which stops working when moved";
            }
            var shallow = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, MaxRecursionDepth = 2, RecurseSubdirectories = true };
            foreach (var pattern in ProjectFiles)
                if (Directory.EnumerateFiles(path, pattern, shallow).Any()) return "it holds code projects: tools and settings use their paths";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>
    /// The paths of the programs running now (the ones Windows lets TidyDeck ask about). Asks Windows for each program's file name
    /// directly: far quicker than reading every program's module list.
    /// </summary>
    public static List<string> RunningPrograms()
    {
        var paths = new List<string>();
        var name = new System.Text.StringBuilder(1024);
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            using (p)
            {
                var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, p.Id);
                if (handle == IntPtr.Zero) continue;
                try
                {
                    var size = name.Capacity;
                    if (QueryFullProcessImageNameW(handle, 0, name, ref size)) paths.Add(name.ToString(0, size));
                }
                finally { CloseHandle(handle); }
            }
        }
        return paths;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int id);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, System.Text.StringBuilder name, ref int size);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}

using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using TidyDeck.Shell;

namespace TidyDeck.Services;

/// <summary>A file (or folder) the clean-up thinks can go, why, and whether it's ticked to start with.</summary>
internal sealed record JunkItem(string Path, string Kind, string Why, long Size, DateTime Modified, bool Ticked, bool IsFolder);

/// <summary>
/// The clean-up: leftovers on the desktop (Office's ~$ lock files and ~WRL temp copies, other .tmp files, unfinished downloads,
/// shortcuts to things that are gone, empty folders) and in Downloads (unfinished downloads, old installers, copies of the same file).
/// It only lists them; the user picks what goes to the Recycle Bin.
/// </summary>
internal static class Junk
{
    public const string Leftovers = "Leftover temp files", Unfinished = "Unfinished downloads", Broken = "Shortcuts to things that are gone",
        Empty = "Empty folders", Installers = "Old installers", Copies = "Copies of the same file";

    /// <summary>The kinds in the order they're shown.</summary>
    public static readonly string[] Kinds = [Leftovers, Unfinished, Broken, Empty, Installers, Copies];

    private static readonly HashSet<string> Partial = [".crdownload", ".part", ".partial", ".download", ".opdownload", ".!ut", ".tmpdl"];
    private static readonly HashSet<string> Setup = [".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle"];

    /// <summary>
    /// What a file is, by its name, size and age (null = not junk). <paramref name="inDownloads"/>: it's in Downloads (installers are only
    /// looked for there).
    /// </summary>
    public static (string Kind, string Why, bool Ticked)? Rule(string name, long size, DateTime modified, DateTime now, bool inDownloads, int installerDays)
    {
        var lower = name.ToLowerInvariant();
        var ext = Path.GetExtension(lower);
        var age = now - modified;
        // Office keeps "~$name.docx" (162 bytes: who has it open) while a document is open and sometimes leaves it behind
        if (lower.StartsWith("~$") && size <= 4096) return (Leftovers, "Office's lock file from a document that was open", true);
        if (lower.StartsWith("~wrl") && ext == ".tmp") return (Leftovers, "Word's temporary copy, left after saving", true);
        if (ext == ".tmp" && age > TimeSpan.FromDays(1)) return (Leftovers, "A temporary file", true);
        if (Partial.Contains(ext) && age > TimeSpan.FromDays(1)) return (Unfinished, "A download that never finished", true);
        if (inDownloads && Setup.Contains(ext) && age > TimeSpan.FromDays(installerDays))
            return (Installers, $"An installer from {Ago(age)} (the program it installed doesn't need it)", false);
        return null;
    }

    public static string Ago(TimeSpan age) => age.TotalDays switch
    {
        < 60 => $"{(int)age.TotalDays} days ago",
        < 730 => $"{(int)(age.TotalDays / 30.4)} months ago",
        _ => $"{(int)(age.TotalDays / 365)} years ago"
    };

    /// <summary>Looks through the desktop (and Downloads, when asked). Runs a while on a big Downloads folder: call it off the UI thread.</summary>
    /// <summary>
    /// Looks on the desktop, in the desktop boxes' folders (<paramref name="boxFolders"/>) and, when set, in Downloads.
    /// </summary>
    public static List<JunkItem> Scan(Settings settings, IReadOnlyList<string>? boxFolders = null, CancellationToken cancel = default)
    {
        // hidden by Windows or the program that made it: it isn't on the desktop even though it's in its folder
        static bool Hidden(FileSystemInfo f) => (f.Attributes & FileAttributes.Hidden) != 0;
        var now = DateTime.Now;
        var found = new List<JunkItem>();
        var skip = new HashSet<string>(settings.NotJunk, StringComparer.OrdinalIgnoreCase);
        var desktop = Paths.UserDesktop;

        void Files(string folder, bool inDownloads)
        {
            IEnumerable<FileInfo> files;
            try { files = new DirectoryInfo(folder).EnumerateFiles(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            foreach (var f in files)
            {
                cancel.ThrowIfCancellationRequested();
                if (skip.Contains(f.FullName)) continue;
                try
                {
                    if (Rule(f.Name, f.Length, f.LastWriteTime, now, inDownloads, settings.OldInstallerDays) is not { } r) continue;
                    // a lock file of a document that's open right now isn't left over
                    if (r.Kind == Leftovers && InUse(f.FullName)) continue;
                    var why = !Hidden(f) ? r.Why : inDownloads ? r.Why + " (a hidden file)" : r.Why + " (hidden: not shown on the desktop)";
                    found.Add(new JunkItem(f.FullName, r.Kind, why, f.Length, f.LastWriteTime, r.Ticked, false));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }

        // the desktop and the boxes' folders (where desktop files live now): leftovers, broken shortcuts, empty folders
        List<string> places = [desktop, .. (boxFolders ?? []).Where(Directory.Exists)];
        foreach (var place in places)
        {
            Files(place, false);
            foreach (var link in Safe(() => Directory.EnumerateFiles(place, "*.lnk")))
            {
                if (skip.Contains(link)) continue;
                if (BrokenTarget(link) is { } target)
                {
                    var info = new FileInfo(link);
                    found.Add(new JunkItem(link, Broken, "Points to " + target + ", which isn't there any more", info.Length, info.LastWriteTime, true, false));
                }
            }
            foreach (var dir in Safe(() => Directory.EnumerateDirectories(place)))
            {
                if (skip.Contains(dir)) continue;
                try
                {
                    var info = new DirectoryInfo(dir);
                    if (Hidden(info) || (info.Attributes & (FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                    if (!Directory.EnumerateFileSystemEntries(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false })
                            .Any(p => !Directory.Exists(p)))
                        found.Add(new JunkItem(dir, Empty, "A folder with nothing in it", 0, Directory.GetLastWriteTime(dir), true, true));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }

        var downloads = Paths.Downloads;
        if (settings.ScanDownloads && Directory.Exists(downloads))
        {
            Files(downloads, true);
            places.Add(downloads);
        }
        found.AddRange(Duplicates(places, skip, cancel));
        return found;
    }

    private static IEnumerable<string> Safe(Func<IEnumerable<string>> list)
    {
        try { return list().ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>True when another program has the file open so that it can't be opened for writing.</summary>
    private static bool InUse(string path)
    {
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    /// <summary>A shortcut's target when it's a local path that's gone (on a drive that's there: an unplugged USB stick doesn't count).</summary>
    public static string? BrokenTarget(string link)
    {
        object? shellLink = null;
        try
        {
            shellLink = new ShellLink();
            ((System.Runtime.InteropServices.ComTypes.IPersistFile)shellLink).Load(link, 0);
            var path = new StringBuilder(1024);
            if (((IShellLinkW)shellLink).GetPath(path, path.Capacity, IntPtr.Zero, 0x4 /* SLGP_RAWPATH */) != 0) return null;
            var target = Environment.ExpandEnvironmentVariables(path.ToString());
            if (target.Length < 3 || !Path.IsPathFullyQualified(target) || target.StartsWith(@"\\")) return null;
            var root = Path.GetPathRoot(target);
            if (root is null || !Directory.Exists(root)) return null;
            if (DriveType(root) is not (System.IO.DriveType.Fixed)) return null;
            return File.Exists(target) || Directory.Exists(target) ? null : target;
        }
        catch { return null; }
        finally
        {
            if (shellLink is not null) Marshal.ReleaseComObject(shellLink);
        }
    }

    private static DriveType DriveType(string root)
    {
        try { return new DriveInfo(root).DriveType; }
        catch { return System.IO.DriveType.Unknown; }
    }

    /// <summary>Files with the same contents (same size, then same SHA-256): every copy but the oldest is listed, unticked.</summary>
    private static IEnumerable<JunkItem> Duplicates(IReadOnlyList<string> folders, HashSet<string> skip, CancellationToken cancel)
    {
        var files = new List<FileInfo>();
        foreach (var folder in folders)
        {
            try { files.AddRange(new DirectoryInfo(folder).EnumerateFiles().Where(f => f.Length >= 1024 && (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        foreach (var sameSize in files.GroupBy(f => f.Length).Where(g => g.Count() > 1))
        {
            var byHash = new Dictionary<string, List<FileInfo>>();
            foreach (var f in sameSize)
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    using var stream = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
                    var hash = Convert.ToHexString(SHA256.HashData(stream));
                    if (!byHash.TryGetValue(hash, out var list)) byHash[hash] = list = [];
                    list.Add(f);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            foreach (var group in byHash.Values.Where(l => l.Count > 1))
            {
                var keep = group.OrderBy(f => f.LastWriteTime).ThenBy(f => f.Name.Length).First();
                foreach (var f in group.Where(f => f != keep && !skip.Contains(f.FullName)))
                    yield return new JunkItem(f.FullName, Copies, $"The same as \"{keep.Name}\" in {Path.GetFileName(keep.DirectoryName)}, which is kept", f.Length, f.LastWriteTime, false, false);
            }
        }
    }

    public static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1024.0 / 1024:0.#} MB",
        _ => $"{bytes / 1024.0 / 1024 / 1024:0.##} GB"
    };
}

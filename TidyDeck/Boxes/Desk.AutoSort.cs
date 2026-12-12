using System.IO;
using System.Windows.Threading;
using TidyDeck.Services;
using TidyDeck.Shell;

namespace TidyDeck.Boxes;

/// <summary>
/// Auto-sort: a file or folder that newly appears on the desktop goes into a box by itself, a few seconds after it stops changing:
/// the box of the user's first matching rule, else the box named after its kind (Documents, Media, …), else "Files". Never what
/// TidyDeck or a drag out of a box just put there, temp files and unfinished downloads, hidden files, or folders that break when moved.
/// </summary>
internal sealed partial class Desk
{
    private FileSystemWatcher? _newFiles;
    private DispatcherTimer? _autoTick;
    private readonly Dictionary<string, (DateTime Due, long Size, int Tries)> _new = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Put on the desktop by TidyDeck or dragged out of a box: left alone (until when).</summary>
    private readonly Dictionary<string, DateTime> _leaveAlone = new(StringComparer.OrdinalIgnoreCase);

    private void StartAutoSort()
    {
        try
        {
            _newFiles = new FileSystemWatcher(Paths.UserDesktop) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
            _newFiles.Created += (_, e) => _ui.BeginInvoke(() => Noticed(e.FullPath));
            _newFiles.Renamed += (_, e) => _ui.BeginInvoke(() => Noticed(e.FullPath));
            _newFiles.EnableRaisingEvents = true;
        }
        catch (Exception e) { Log.Write(e, "Watch the desktop"); }
        _autoTick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _autoTick.Tick += (_, _) => AutoSortTick();
        _autoTick.Start();
    }

    private void StopAutoSort()
    {
        _autoTick?.Stop();
        _newFiles?.Dispose();
        _newFiles = null;
    }

    /// <summary>Files TidyDeck just put on the desktop (taken out of a box, undo): auto-sort leaves them there.</summary>
    private void Arrived(IEnumerable<Moved> moved)
    {
        foreach (var m in moved)
            if (Paths.Same(Path.GetDirectoryName(m.To) ?? "", Paths.UserDesktop)) LeaveAlone(m.To);
    }

    /// <summary>Auto-sort leaves this desktop path alone (it was put there on purpose).</summary>
    public void LeaveAlone(string path)
    {
        _leaveAlone[path] = DateTime.UtcNow.AddMinutes(2);
        _new.Remove(path);
    }

    private void Noticed(string path)
    {
        if (!Store.Current.AutoSort) return;
        if (_leaveAlone.TryGetValue(path, out var until) && until > DateTime.UtcNow) return;
        _new[path] = (DateTime.UtcNow.AddSeconds(Math.Max(3, Store.Current.AutoSortDelay)), -1, 0);
    }

    private bool _autoBusy;

    private async void AutoSortTick()
    {
        var now = DateTime.UtcNow;
        foreach (var old in _leaveAlone.Where(p => p.Value < now).Select(p => p.Key).ToList()) _leaveAlone.Remove(old);
        if (!Store.Current.AutoSort)
        {
            _new.Clear();
            return;
        }
        if (_new.Count == 0 || _undoing || Busy || _autoBusy) return;
        var candidates = new List<string>();
        foreach (var (path, state) in _new.ToList())
        {
            if (state.Due > now) continue;
            _new.Remove(path);
            // (Windows may say "new" before TidyDeck marks what it put there itself)
            if (_leaveAlone.ContainsKey(path) || !Paths.Same(Path.GetDirectoryName(path) ?? "", Paths.UserDesktop) || LeftAlone(path)) continue;
            // still being written: look again in a moment (for up to two minutes)
            var size = SizeOf(path);
            if (size != state.Size || InUse(path))
            {
                if (state.Tries < 40) _new[path] = (now.AddSeconds(3), size, state.Tries + 1);
                continue;
            }
            candidates.Add(path);
        }
        if (candidates.Count == 0) return;
        // folders that break when moved are left alone: that check reads folders, so not on the UI thread
        _autoBusy = true;
        List<string> safe;
        try
        {
            var running = candidates.Any(Directory.Exists) ? await Task.Run(MoveRisk.RunningPrograms) : [];
            safe = await Task.Run(() => candidates.Where(c => MoveRisk.Of(c, running) is null).ToList());
        }
        finally { _autoBusy = false; }
        var ready = new List<(string Path, Box Box)>();
        foreach (var path in safe)
            if (!_leaveAlone.ContainsKey(path) && BoxFor(path) is { } box) ready.Add((path, box));
        if (ready.Count == 0) return;
        var step = new UndoStep(ready.Count == 1 ? $"Undo auto-sorting \"{Path.GetFileName(ready[0].Path)}\"" : $"Undo auto-sorting {ready.Count} items");
        foreach (var group in ready.GroupBy(r => r.Box)) MoveInto(group.Key, [.. group.Select(r => r.Path)], step: step);
    }

    /// <summary>Things auto-sort never moves.</summary>
    private static bool LeftAlone(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return true;
            if ((File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0) return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
        return AutoSorting.StillBusy(Path.GetFileName(path));
    }

    private static long SizeOf(string path)
    {
        try { return File.Exists(path) ? new FileInfo(path).Length : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return -2; }
    }

    private static bool InUse(string path)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>The box a new desktop item goes in: the first rule that matches, else its kind's box, else "Files" (null = none).</summary>
    public Box? BoxFor(string path)
    {
        var name = Path.GetFileName(path.TrimEnd('\\'));
        var boxes = Boxes.Where(b => b.Managed).ToList();
        foreach (var rule in Store.Current.AutoRules)
            if (AutoSorting.Matches(name, rule.Pattern) && boxes.FirstOrDefault(b => b.Id == rule.Box) is { } chosen) return chosen;
        Box? Named(string title) => boxes.FirstOrDefault(b => string.Equals(b.Title, title, StringComparison.CurrentCultureIgnoreCase));
        return Named(Sorter.Kind(ShellItems.Info(path))) ?? Named("Files");
    }
}

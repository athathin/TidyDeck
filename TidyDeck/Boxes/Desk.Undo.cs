using System.IO;
using TidyDeck.Services;
using TidyDeck.Shell;

namespace TidyDeck.Boxes;

/// <summary>Something TidyDeck did to files that Undo can put back: moves, copies it made, boxes it made or removed.</summary>
internal sealed class UndoStep(string what)
{
    /// <summary>"Undo sorting the desktop" (the tray menu's and the box menu's line).</summary>
    public string What { get; } = what;
    public List<Moved> Moves { get; init; } = [];
    /// <summary>Copies TidyDeck made (undo sends them to the Recycle Bin).</summary>
    public List<string> Copies { get; } = [];
    /// <summary>Boxes made for this (they go again when undo leaves them empty).</summary>
    public List<string> MadeBoxes { get; } = [];
    /// <summary>A box this removed (it comes back, with its files).</summary>
    public Box? Removed { get; init; }
    /// <summary>Where moved desktop items sat (they go back there).</summary>
    public Dictionary<string, (int X, int Y)> Spots { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Recorded { get; set; }
    /// <summary>Only icons were moved around on the desktop (Arrange by kind): undo puts them back in <see cref="Spots"/>.</summary>
    public bool Arranged { get; init; }

    public bool IsEmpty => Moves.Count == 0 && Copies.Count == 0 && Removed is null && !(Arranged && Spots.Count > 0);
}

internal sealed partial class Desk
{
    private readonly List<UndoStep> _undo = [];
    private bool _undoing;

    /// <summary>What Undo would do now ("Undo sorting the desktop"), or null.</summary>
    public string? UndoText => _undo.Count > 0 ? _undo[^1].What : null;

    /// <summary>Undo can do something (or stopped being able to).</summary>
    public event Action? UndoChanged;

    /// <summary>Keeps a step for Undo (once; the last 20).</summary>
    private void Record(UndoStep step)
    {
        if (step.IsEmpty) return;
        if (!step.Recorded)
        {
            step.Recorded = true;
            _undo.Add(step);
            if (_undo.Count > 20) _undo.RemoveAt(0);
        }
        UndoChanged?.Invoke();
    }

    /// <summary>
    /// Puts the last step back: moved files go back where they were (a name that's taken meanwhile gets " (2)"), copies go to the
    /// Recycle Bin, a removed box comes back, boxes made for it go when they're left empty.
    /// </summary>
    public void Undo()
    {
        if (_undoing || _undo.Count == 0) return;
        var step = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        UndoChanged?.Invoke();
        if (step.Arranged)
        {
            Refresh();
            MoveOrLater(step.Spots);
            return;
        }
        _undoing = true;

        if (step.Removed is { } removed && Boxes.All(b => b.Id != removed.Id))
        {
            try { Directory.CreateDirectory(removed.Folder); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write(e, "Undo: box folder"); }
            removed.Stack = null;
            removed.TabActive = false;
            Boxes.Add(removed);
            Save();
            Open(removed);
        }

        var moves = step.Moves.AsEnumerable().Reverse().Where(m => File.Exists(m.To) || Directory.Exists(m.To)).ToList();
        var copies = step.Copies.ToList();
        Run(() =>
        {
            var back = new List<Moved>();
            foreach (var group in moves.GroupBy(m => Path.GetDirectoryName(m.From.TrimEnd('\\')) ?? "", StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(group.Key)) continue;
                back.AddRange(ShellItems.Transfer([.. group.Select(m => m.To)], group.Key, true));
            }
            if (copies.Count > 0) ShellItems.Bin(copies);
            return back;
        }, back =>
        {
            _undoing = false;
            Arrived(back);
            // files back in a desktop box keep their order there
            foreach (var box in Boxes.Where(b => b.Managed))
            {
                var mine = back.Where(m => Paths.Same(Path.GetDirectoryName(m.To) ?? "", box.Folder)).Select(m => m.To).ToList();
                if (mine.Count > 0) Insert(box, mine, -1);
                box.Items.RemoveAll(n => back.Any(m => string.Equals(m.From, n, StringComparison.OrdinalIgnoreCase)));
            }
            foreach (var id in step.MadeBoxes)
                if (Boxes.FirstOrDefault(b => b.Id == id) is { } made && Contents(made.Folder).Count == 0 && made.Pins.Count == 0)
                {
                    Boxes.Remove(made);
                    if (_windows.Remove(made.Id, out var w)) w.Close();
                    try { Directory.Delete(made.Folder); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write(e, "Undo: remove box folder"); }
                }
            Save();
            foreach (var w in _windows.Values) w.Reload();
            // back on the desktop: where they were
            var spots = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in back)
                if (step.Spots.TryGetValue(m.To, out var at)) spots[m.To] = at;
            Refresh();
            MoveOrLater(spots);
        });
    }
}

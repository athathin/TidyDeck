using System.IO;
using TidyDeck.Services;
using TidyDeck.Shell;

namespace TidyDeck.Boxes;

internal sealed partial class Desk
{
    /// <summary>The kinds in the order Arrange lines them up (left to right).</summary>
    private static readonly string[] ArrangeOrder = ["Folders", "Apps", "Documents", "Media", "Archives", "Files"];

    /// <summary>
    /// "Arrange by kind": the icons on the desktop line up in columns by what they are (folders, apps, documents, pictures and
    /// music, archives, other files), each kind in columns of its own, by name, from the top left of the main screen and clear of
    /// boxes. Nothing moves to another folder: only the icons' places change, and Undo puts them back. Returns how many moved.
    /// </summary>
    public int ArrangeByKind()
    {
        if (!View.Connected && !View.Connect()) return 0;
        Refresh();
        var icons = Loose().ToList();
        if (icons.Count == 0) return 0;
        var names = StringComparer.CurrentCultureIgnoreCase;
        var groups = icons.Select(i => (Icon: i, Info: ShellItems.Info(i.Name)))
            // This PC, the Recycle Bin and the like stay first, as Windows puts them
            .GroupBy(x => x.Info.IsVirtual ? "" : Sorter.Kind(x.Info))
            .OrderBy(g => g.Key.Length == 0 ? -1 : Array.IndexOf(ArrangeOrder, g.Key))
            .Select(g => g.OrderBy(x => x.Info.Display, names).Select(x => x.Icon).ToList())
            .ToList();
        var grid = Grid();
        var area = Areas.FirstOrDefault(a => a.Contains(0, 0), Areas[0]);
        var taken = _windows.Values.Select(w => w.ShownRect).ToList();
        var spots = Placement.GroupColumns([.. groups.Select(g => g.Count)], area, taken, grid, View.Area);

        var step = new UndoStep("Undo arranging the desktop") { Arranged = true };
        var moves = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        for (var g = 0; g < groups.Count; g++)
            for (var i = 0; i < groups[g].Count && i < spots[g].Count; i++)
            {
                var icon = groups[g][i];
                step.Spots[icon.Name] = (icon.X, icon.Y);
                moves[icon.Name] = spots[g][i];
            }
        if (moves.Count == 0) return 0;
        Record(step);
        MoveOrLater(moves);
        return moves.Count;
    }
}

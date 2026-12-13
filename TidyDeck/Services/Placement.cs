namespace TidyDeck.Services;

/// <summary>Where things go on the desktop: snapping boxes, free spots for icons, parking boxed icons out of sight, fitting boxes to screens.</summary>
internal static class Placement
{
    /// <summary>The space boxes keep from each other and from a screen's edge when they snap.</summary>
    public const int Gap = 8;

    /// <summary>How close (in pixels) an edge must come before it snaps.</summary>
    public const int Reach = 14;

    // ---------- snapping ----------

    /// <summary>A moved box's new top-left corner after snapping to the screens' edges and to other boxes.</summary>
    public static (int X, int Y) SnapMove(Rect r, IReadOnlyList<Rect> areas, IReadOnlyList<Rect> others)
    {
        var (xs, ys) = Lines(areas, others);
        var x = r.X;
        var y = r.Y;
        // left edge, else right edge, onto the nearest line
        var bestX = Reach + 1;
        foreach (var line in xs)
        {
            if (Math.Abs(r.X - line) < bestX) { bestX = Math.Abs(r.X - line); x = line; }
            if (Math.Abs(r.Right - line) < bestX) { bestX = Math.Abs(r.Right - line); x = line - r.W; }
        }
        var bestY = Reach + 1;
        foreach (var line in ys)
        {
            if (Math.Abs(r.Y - line) < bestY) { bestY = Math.Abs(r.Y - line); y = line; }
            if (Math.Abs(r.Bottom - line) < bestY) { bestY = Math.Abs(r.Bottom - line); y = line - r.H; }
        }
        return (x, y);
    }

    /// <summary>A resized box's edges after snapping the ones being dragged (left/top/right/bottom flags).</summary>
    public static Rect SnapSize(Rect r, bool left, bool top, bool right, bool bottom, IReadOnlyList<Rect> areas, IReadOnlyList<Rect> others)
    {
        var (xs, ys) = Lines(areas, others);
        int Nearest(int v, List<int> lines)
        {
            var best = Reach + 1;
            var to = v;
            foreach (var line in lines)
                if (Math.Abs(v - line) < best) { best = Math.Abs(v - line); to = line; }
            return to;
        }
        var l = left ? Nearest(r.X, xs) : r.X;
        var t = top ? Nearest(r.Y, ys) : r.Y;
        var rr = right ? Nearest(r.Right, xs) : r.Right;
        var b = bottom ? Nearest(r.Bottom, ys) : r.Bottom;
        return new Rect(l, t, Math.Max(1, rr - l), Math.Max(1, b - t));
    }

    /// <summary>The lines edges snap to: each screen's work area (inset by the gap) and each other box's edges (with the gap outside).</summary>
    private static (List<int> Xs, List<int> Ys) Lines(IReadOnlyList<Rect> areas, IReadOnlyList<Rect> others)
    {
        var xs = new List<int>();
        var ys = new List<int>();
        foreach (var a in areas)
        {
            xs.Add(a.X + Gap); xs.Add(a.Right - Gap);
            ys.Add(a.Y + Gap); ys.Add(a.Bottom - Gap);
        }
        foreach (var o in others)
        {
            // line up with its edges, or sit next to it with the gap
            xs.Add(o.X); xs.Add(o.Right); xs.Add(o.X - Gap); xs.Add(o.Right + Gap);
            ys.Add(o.Y); ys.Add(o.Bottom); ys.Add(o.Y - Gap); ys.Add(o.Bottom + Gap);
        }
        return (xs, ys);
    }

    // ---------- free spots for icons ----------

    /// <summary>The grid Explorer lines icons up on: its spacing, and where its first cell starts.</summary>
    public readonly record struct Grid(int W, int H, int OffsetX, int OffsetY);

    /// <summary>Explorer's grid, guessed from icons already on the desktop (their positions modulo the spacing), else its usual one.</summary>
    public static Grid GuessGrid(int w, int h, IEnumerable<(int X, int Y)> icons, Rect area)
    {
        var offX = icons.Select(i => Mod(i.X - area.X, w)).GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => (int?)g.Key).FirstOrDefault() ?? Math.Max(0, (w - 48) / 2);
        var offY = icons.Select(i => Mod(i.Y - area.Y, h)).GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => (int?)g.Key).FirstOrDefault() ?? 2;
        return new Grid(w, h, offX, offY);
    }

    private static int Mod(int a, int m) => (a % m + m) % m;

    /// <summary>
    /// <paramref name="count"/> free icon spots (grid cells not covered by an icon or a box) inside the screens' work areas, the ones inside
    /// <paramref name="prefer"/> first (row by row), then the nearest to its top-left corner.
    /// </summary>
    public static List<(int X, int Y)> FreeSpots(int count, Rect prefer, IReadOnlyList<Rect> areas, IReadOnlyList<Rect> taken, Grid grid, Rect desktop)
    {
        var result = new List<(int X, int Y)>();
        if (count <= 0) return result;
        var busy = new List<Rect>(taken);
        var cells = new List<(int X, int Y, bool Inside, long Distance)>();
        foreach (var a in areas)
        {
            var startX = desktop.X + grid.OffsetX + (int)Math.Ceiling((a.X - desktop.X - grid.OffsetX) / (double)grid.W) * grid.W;
            var startY = desktop.Y + grid.OffsetY + (int)Math.Ceiling((a.Y - desktop.Y - grid.OffsetY) / (double)grid.H) * grid.H;
            for (var y = startY; y + grid.H - grid.OffsetY <= a.Bottom; y += grid.H)
                for (var x = startX; x + grid.W - grid.OffsetX <= a.Right; x += grid.W)
                {
                    var cell = Cell(x, y, grid);
                    var inside = prefer.Contains(cell.X + cell.W / 2, cell.Y + cell.H / 2) && cell.X >= prefer.X - grid.OffsetX && cell.Right <= prefer.Right + grid.OffsetX;
                    long dx = x - prefer.X, dy = y - prefer.Y;
                    cells.Add((x, y, inside, dx * dx + dy * dy));
                }
        }
        // inside the preferred rectangle row by row (reading order), then outside by distance
        foreach (var c in cells.OrderBy(c => c.Inside ? 0 : 1).ThenBy(c => c.Inside ? c.Y : 0).ThenBy(c => c.Inside ? c.X : c.Distance))
        {
            var cell = Cell(c.X, c.Y, grid);
            if (busy.Any(b => b.Overlaps(cell))) continue;
            result.Add((c.X, c.Y));
            busy.Add(cell);
            if (result.Count == count) break;
        }
        return result;
    }

    /// <summary>
    /// Spots for groups of icons laid out by kind (pure, tested): column by column from the top left of <paramref name="area"/>, each
    /// group starting a new column so kinds never share one, skipping cells under <paramref name="taken"/> (boxes). A group that runs out
    /// of room gets fewer spots.
    /// </summary>
    public static List<List<(int X, int Y)>> GroupColumns(IReadOnlyList<int> sizes, Rect area, IReadOnlyList<Rect> taken, Grid grid, Rect desktop)
    {
        var startX = desktop.X + grid.OffsetX + (int)Math.Ceiling((area.X - desktop.X - grid.OffsetX) / (double)grid.W) * grid.W;
        var startY = desktop.Y + grid.OffsetY + (int)Math.Ceiling((area.Y - desktop.Y - grid.OffsetY) / (double)grid.H) * grid.H;
        var columns = new List<List<(int X, int Y)>>();
        for (var x = startX; x + grid.W - grid.OffsetX <= area.Right; x += grid.W)
        {
            var column = new List<(int X, int Y)>();
            for (var y = startY; y + grid.H - grid.OffsetY <= area.Bottom; y += grid.H)
                if (!taken.Any(t => t.Overlaps(Cell(x, y, grid)))) column.Add((x, y));
            if (column.Count > 0) columns.Add(column);
        }
        var result = new List<List<(int X, int Y)>>();
        var c = 0;
        foreach (var size in sizes)
        {
            var spots = new List<(int X, int Y)>();
            while (spots.Count < size && c < columns.Count)
            {
                var column = columns[c];
                var take = Math.Min(size - spots.Count, column.Count);
                spots.AddRange(column.Take(take));
                // the column's rest stays empty when this group ends in it: the next kind starts a new column
                c++;
            }
            result.Add(spots);
        }
        return result;
    }

    /// <summary>The room an icon at (x, y) takes: its grid cell (the position is the icon's spot inside the cell).</summary>
    public static Rect Cell(int x, int y, Grid grid) => new(x - grid.OffsetX, y - grid.OffsetY, grid.W, grid.H);

    // ---------- new boxes ----------

    /// <summary>A free place for a new box of this size (not over another box), scanning from the top left of the main screen.</summary>
    public static (int X, int Y) FreePlace(int w, int h, Rect area, IReadOnlyList<Rect> boxes, IReadOnlyList<Rect> icons)
    {
        for (var pass = 0; pass < 2; pass++)
            for (var x = area.X + Gap * 2; x + w <= area.Right - Gap; x += 24)
                for (var y = area.Y + Gap * 2; y + h <= area.Bottom - Gap; y += 24)
                {
                    var r = new Rect(x - Gap, y - Gap, w + Gap * 2, h + Gap * 2);
                    if (boxes.Any(b => b.Overlaps(r))) continue;
                    // the first pass also keeps clear of loose icons
                    if (pass == 0 && icons.Any(i => i.Overlaps(r))) continue;
                    return (x, y);
                }
        return (area.X + Gap * 4, area.Y + Gap * 4);
    }

    // ---------- screens changing ----------

    /// <summary>
    /// A box's place on a new screen setup: it stays where it is if it's still fully on a screen; else it keeps its relative place on the
    /// screen it was on (or the main one), shrunk to fit if needed.
    /// </summary>
    public static Rect Fit(Rect box, IReadOnlyList<Rect> oldAreas, IReadOnlyList<Rect> newAreas)
    {
        if (newAreas.Count == 0) return box;
        if (newAreas.Any(a => a.X <= box.X && a.Y <= box.Y && box.Right <= a.Right && box.Bottom <= a.Bottom)) return box;
        var (cx, cy) = box.Center;
        var oldIndex = -1;
        for (var i = 0; i < oldAreas.Count; i++)
            if (oldAreas[i].Contains(cx, cy)) { oldIndex = i; break; }
        var target = oldIndex >= 0 && oldIndex < newAreas.Count ? newAreas[oldIndex] : newAreas[0];
        var w = Math.Min(box.W, target.W - Gap * 2);
        var h = Math.Min(box.H, target.H - Gap * 2);
        int x, y;
        if (oldIndex >= 0)
        {
            var from = oldAreas[oldIndex];
            // the same relative place (by its top-left corner's share of the free room)
            var fx = from.W - box.W <= 0 ? 0 : (box.X - from.X) / (double)(from.W - box.W);
            var fy = from.H - box.H <= 0 ? 0 : (box.Y - from.Y) / (double)(from.H - box.H);
            x = target.X + (int)Math.Round(Math.Clamp(fx, 0, 1) * (target.W - w));
            y = target.Y + (int)Math.Round(Math.Clamp(fy, 0, 1) * (target.H - h));
        }
        else
        {
            x = box.X;
            y = box.Y;
        }
        x = Math.Clamp(x, target.X + Gap, Math.Max(target.X + Gap, target.Right - w - Gap));
        y = Math.Clamp(y, target.Y + Gap, Math.Max(target.Y + Gap, target.Bottom - h - Gap));
        return new Rect(x, y, w, h);
    }

    /// <summary>A box's size for a number of icons (up to four columns, up to four rows; more scroll), in device-independent pixels.</summary>
    public static (double W, double H) SizeFor(int count, double tileW, double tileH, double title, double pad)
    {
        var columns = Math.Clamp((int)Math.Ceiling(Math.Sqrt(Math.Max(1, count))), 2, 4);
        var rows = Math.Clamp((int)Math.Ceiling(Math.Max(1, count) / (double)columns), 1, 4);
        return (columns * tileW + pad * 2 + 6, title + rows * tileH + pad * 2);
    }
}

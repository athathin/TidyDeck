using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using TidyDeck.Services;
using TidyDeck.Shell;

namespace TidyDeck.Boxes;

/// <summary>Sizes shared by boxes, in device-independent pixels.</summary>
internal static class Look
{
    public const double Title = 30, Pad = 6;

    public static double TileW(int icon) => Math.Max(80, icon + 36);

    public static double TileH(int icon) => icon + 50;

    public static int IconOf(Box box) => box.IconSize > 0 ? box.IconSize : Store.Current.IconSize;
}

/// <summary>
/// The desktop's boxes: their windows, their folders (a desktop box's files live in its own folder, so they're off Explorer's
/// desktop), hiding everything on a double-click, and keeping arrangements per screen setup. Lives on the UI thread.
/// </summary>
internal sealed partial class Desk
{
    public DesktopView View { get; } = new();

    private readonly JsonFile<BoxSet> _file = new("boxes.json");
    private readonly Dictionary<string, BoxWindow> _windows = [];
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private DispatcherTimer? _tick;
    private List<DeskIcon> _icons = [];
    private string _screens = "";
    private List<Rect> _areas = [];
    private MouseHook? _hook;
    private HwndSource? _messages;
    private uint _taskbarCreated;
    private DateTime _rememberAt = DateTime.MaxValue;
    private string _lastLoose = "";
    private bool _started;

    /// <summary>The boxes or what's in them changed (the window's Boxes page follows).</summary>
    public event Action? Changed;

    /// <summary>Hidden or shown (double-click, tray).</summary>
    public event Action? HiddenChanged;

    /// <summary>Icons being dragged out of a box right now.</summary>
    public static (BoxWindow From, List<string> Names)? Dragging;

    public bool Hidden { get; private set; }

    /// <summary>The boxes (the live list: change it on the UI thread, then call <see cref="Save"/>).</summary>
    public List<Box> Boxes => _file.Use(s => s.Boxes);

    public bool FirstRun { get; private set; }

    /// <summary>Set while a box is moved or resized (Refresh waits: no pauses while the mouse moves it).</summary>
    public bool Busy { get; set; }

    public void Start()
    {
        FirstRun = !_file.Exists;
        // TidyDeck ended without putting Windows' icons back on: do it now
        if (Store.Current.IconsHiddenByUs)
        {
            if (View.Connect()) View.SetIconsShowing(true);
            Store.Update(x => x.IconsHiddenByUs = false);
        }
        Upgrade();
        HidePins();
        View.Connect();
        _screens = Screens.Signature();
        _areas = Screens.WorkAreas();
        foreach (var box in Boxes) Open(box);
        Refresh();
        _tick = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };   // screen changes also come as messages; TidyDeck's own moves look again sooner
        _tick.Tick += (_, _) => Refresh();
        _tick.Start();
        _hook = new MouseHook(_ui, OnDoubleClick);
        _hook.Start();
        ListenForWindows();
        StartAutoSort();
        _started = true;
    }

    /// <summary>
    /// Boxes from TidyDeck 0.1 only listed desktop icons (those are back on the desktop): they go, and sorting again makes folder boxes
    /// (nothing moves on disk without being asked). A desktop box whose folder went missing gets it back.
    /// </summary>
    private void Upgrade()
    {
        _file.Change(s =>
        {
            if (s.Version < 2)
            {
                var old = s.Boxes.RemoveAll(b => b.Portal is null);
                if (old > 0) Log.Write($"Upgrade: {old} icon-list box(es) from 0.1 removed (their icons are on the desktop)");
                s.Version = 2;
            }
            foreach (var box in s.Boxes.Where(b => b.Managed))
            {
                if (box.Portal is not null && Directory.Exists(box.Portal)) continue;
                try
                {
                    box.Portal ??= Paths.Free(Storage(), Paths.SafeName(box.Title));
                    Directory.CreateDirectory(box.Portal);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write(e, "Box folder " + box.Portal); }
            }
        });
    }

    private static string Storage()
    {
        Directory.CreateDirectory(Paths.Storage);
        return Paths.Storage;
    }

    // ---------- keeping up with Explorer ----------

    /// <summary>Reads the desktop's icons (for free places and layouts) and notices new screens.</summary>
    public void Refresh()
    {
        if (Busy) return;
        var screens = Screens.Signature();
        if (_started && screens != _screens) ScreensChanged(screens);

        if (!View.Connected && !View.Connect()) return;
        var icons = View.Read();
        if (icons is null) return;   // Explorer went away; connect again next time
        _icons = icons;
        PlacePending(icons);
        CheckRecycleBin();

        // the arrangement for this screen setup, a little after the icons move (or a box changes)
        var loose = string.Join("|", icons.Select(i => $"{i.Name}@{i.X},{i.Y}"));
        if (loose != _lastLoose)
        {
            _lastLoose = loose;
            if (_rememberAt == DateTime.MaxValue) _rememberAt = DateTime.UtcNow.AddSeconds(10);
        }
        if (DateTime.UtcNow >= _rememberAt)
        {
            _rememberAt = DateTime.MaxValue;
            Layouts.RememberDisplay(Capture(""));
        }
    }

    /// <summary>Spots for icons that are coming onto the desktop (Explorer lists a moved-in file a moment later).</summary>
    private readonly Dictionary<string, (int X, int Y, DateTime Until)> _pending = new(StringComparer.OrdinalIgnoreCase);

    private void PlacePending(List<DeskIcon> icons)
    {
        if (_pending.Count == 0) return;
        var now = DateTime.UtcNow;
        var moves = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        foreach (var icon in icons)
            if (_pending.Remove(icon.Name, out var spot)) moves[icon.Name] = (spot.X, spot.Y);
        foreach (var gone in _pending.Where(p => p.Value.Until < now).Select(p => p.Key).ToList()) _pending.Remove(gone);
        if (moves.Count > 0) View.Move(moves);
        if (_pending.Count > 0) RefreshSoon();
    }

    /// <summary>Moves icons now if Explorer shows them, else as soon as it does.</summary>
    private void MoveOrLater(IReadOnlyDictionary<string, (int X, int Y)> spots)
    {
        var shown = new HashSet<string>(_icons.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
        var now = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, at) in spots)
        {
            if (shown.Contains(name)) now[name] = at;
            else _pending[name] = (at.X, at.Y, DateTime.UtcNow.AddSeconds(15));
        }
        if (now.Count > 0) View.Move(now);
        if (_pending.Count > 0) RefreshSoon();
    }

    private DispatcherTimer? _soon;

    /// <summary>Another look in a moment.</summary>
    private void RefreshSoon()
    {
        _soon ??= new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
        _soon.Tick -= SoonTick;
        _soon.Tick += SoonTick;
        _soon.Stop();
        _soon.Start();
    }

    private void SoonTick(object? sender, EventArgs e)
    {
        _soon?.Stop();
        Refresh();
    }

    /// <summary>The icons on Explorer's desktop now.</summary>
    public List<DeskIcon> Loose() => _icons;

    // ---------- screens and Explorer restarting ----------

    /// <summary>A hidden window for Windows' broadcasts: Explorer started again (TaskbarCreated), screens or the work area changed.</summary>
    private void ListenForWindows()
    {
        _taskbarCreated = Native.RegisterWindowMessageW("TaskbarCreated");
        _messages = new HwndSource(new HwndSourceParameters("TidyDeck messages") { Width = 0, Height = 0, WindowStyle = 0 });
        _messages.AddHook((IntPtr _, int msg, IntPtr w, IntPtr _, ref bool _) =>
        {
            if (msg == (int)_taskbarCreated) _ui.BeginInvoke(ExplorerRestarted, DispatcherPriority.Background);
            else if (msg == 0x0312 /* WM_HOTKEY */ && w == HotkeyId) _ui.BeginInvoke(() => SetFront(!Front));
            else if (msg is 0x007E /* WM_DISPLAYCHANGE */ || (msg == 0x001A /* WM_SETTINGCHANGE */ && w == 0x2F /* SPI_SETWORKAREA */))
                _ui.BeginInvoke(async () =>
                {
                    await Task.Delay(1500);   // let Windows finish rearranging
                    Refresh();
                }, DispatcherPriority.Background);
            return IntPtr.Zero;
        });
        Hotkey(Store.Current.FrontHotkey);
    }

    private void ExplorerRestarted()
    {
        View.Release();
        if (!View.Connect()) return;
        foreach (var w in _windows.Values) w.AttachToDesktop();
        if (Hidden && Store.Current.HideLooseToo) View.SetIconsShowing(false);
        Refresh();
    }

    /// <summary>
    /// The screens changed (another resolution, a screen added or taken away): the arrangement last used with this setup comes back if
    /// there is one; else boxes that would be off-screen move back onto a screen.
    /// </summary>
    private void ScreensChanged(string screens)
    {
        var oldAreas = _areas;
        _screens = screens;
        _areas = Screens.WorkAreas();
        _rememberAt = DateTime.MaxValue;
        if (Layouts.ForDisplay(screens) is { } known)
        {
            foreach (var box in Boxes)
                if (known.Boxes.FirstOrDefault(b => b.Id == box.Id) is { } then)
                    (box.X, box.Y, box.W, box.H) = (then.X, then.Y, then.W, then.H);
                else Fit(box, oldAreas);
            if (View.Connected || View.Connect())
                MoveOrLater(known.Icons.ToDictionary(kv => kv.Key, kv => (kv.Value.X, kv.Value.Y), StringComparer.OrdinalIgnoreCase));
        }
        else
            foreach (var box in Boxes) Fit(box, oldAreas);
        _file.Change(_ => { });
        foreach (var w in _windows.Values) w.Place();
        Changed?.Invoke();
    }

    private void Fit(Box box, List<Rect> oldAreas)
    {
        var r = Placement.Fit(box.Bounds, oldAreas, _areas);
        (box.X, box.Y, box.W, box.H) = (r.X, r.Y, r.W, r.H);
    }

    public IReadOnlyList<Rect> Areas => _areas.Count > 0 ? _areas : Screens.WorkAreas();

    public string ScreenSetup => _screens;

    // ---------- boxes ----------

    /// <summary>Saves the boxes (and remembers the arrangement for this screen setup soon).</summary>
    public void Save()
    {
        _file.Change(_ => { });
        _rememberAt = DateTime.UtcNow.AddSeconds(3);
        Changed?.Invoke();
    }

    private void Open(Box box)
    {
        var w = new BoxWindow(box, this);
        _windows[box.Id] = w;
        if (!Hidden && box.Showing) w.Show();
    }

    public BoxWindow? WindowOf(Box box) => _windows.GetValueOrDefault(box.Id);

    /// <summary>The desktop box whose folder this is (or holds this file), if any.</summary>
    public Box? BoxOf(string path)
    {
        var parent = Path.GetDirectoryName(path.TrimEnd('\\')) ?? "";
        return Boxes.FirstOrDefault(b => b.Managed && Paths.Same(b.Folder, parent));
    }

    /// <summary>The other boxes' rectangles as they show now (a rolled-up one is just its title strip).</summary>
    public List<Rect> OtherRects(Box except) =>
        [.. _windows.Values.Where(w => w.Box != except && w.IsVisible).Select(w => w.ShownRect)];

    /// <summary>
    /// A new box at a free place (or the given one): a folder portal when a folder is given, else a desktop box with a folder of its
    /// own; <paramref name="items"/> move into it.
    /// </summary>
    public Box? NewBox(string title, IReadOnlyList<string>? items = null, string? portal = null, (int X, int Y)? at = null, (int W, int H)? size = null)
    {
        var screen = Screens.All().FirstOrDefault(s => s.Primary) ?? Screens.At(0, 0);
        var icon = Store.Current.IconSize;
        var (dw, dh) = Placement.SizeFor(items?.Count ?? 6, Look.TileW(icon), Look.TileH(icon), Look.Title, Look.Pad);
        var w = size?.W ?? (int)Math.Round(dw * screen.Scale);
        var h = size?.H ?? (int)Math.Round(dh * screen.Scale);
        var spot = at ?? Placement.FreePlace(w, h, screen.Work, [.. _windows.Values.Select(x => x.ShownRect)], LooseCells());
        var box = new Box { Title = title, X = spot.X, Y = spot.Y, W = w, H = h, Portal = portal, Managed = portal is null, Sort = portal is null ? "manual" : "name", View = portal is null ? "icons" : "list" };
        if (portal is null)
        {
            try
            {
                box.Portal = Paths.Free(Storage(), Paths.SafeName(title));
                Directory.CreateDirectory(box.Portal);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Dialog.Tell(null, "Can't make the box's folder", e.Message);
                return null;
            }
        }
        Boxes.Add(box);
        Save();
        Open(box);
        if (items is { Count: > 0 }) MoveInto(box, items);
        return box;
    }

    /// <summary>The grid cells the desktop's icons sit in.</summary>
    private List<Rect> LooseCells()
    {
        var grid = Grid();
        return [.. Loose().Select(i => Placement.Cell(i.X, i.Y, grid))];
    }

    private Placement.Grid Grid()
    {
        var (w, h) = View.Spacing;
        var desktop = View.Connected ? View.Area : new Rect(0, 0, 1920, 1080);
        return Placement.GuessGrid(w, h, Loose().Select(i => (i.X, i.Y)), desktop);
    }

    /// <summary>Only files and folders can go in a desktop box (This PC, the Recycle Bin, â€¦ stay on the desktop).</summary>
    public static bool CanBox(string name) => Path.IsPathFullyQualified(name) && (File.Exists(name) || Directory.Exists(name));

    /// <summary>
    /// Moves files and folders into a desktop box's folder (Windows' own progress and error dialogs; a name that's taken gets " (2)"),
    /// before <paramref name="index"/> in its order (-1 = at the end). <paramref name="copy"/> copies instead.
    /// </summary>
    public void MoveInto(Box box, IReadOnlyList<string> names, int index = -1, bool copy = false, UndoStep? step = null)
    {
        if (!box.Managed) return;
        var pins = names.Where(DesktopIcons.IsVirtual).ToList();
        if (pins.Count > 0) Pin(box, pins);
        var files = names.Where(CanBox).ToList();
        if (files.Count == 0) return;
        step ??= new UndoStep($"Undo moving {Count(files)} into \"{box.Title}\"");
        // where they sat on the desktop, for undo
        foreach (var icon in _icons.Where(i => files.Contains(i.Name, StringComparer.OrdinalIgnoreCase))) step.Spots[icon.Name] = (icon.X, icon.Y);
        var folder = box.Folder;
        Run(() => ShellItems.Transfer(files, folder, !copy), moved =>
        {
            if (moved.Count > 0) Insert(box, [.. moved.Select(m => m.To)], index);
            if (copy) step.Copies.AddRange(moved.Select(m => m.To));
            else step.Moves.AddRange(moved);
            Record(step);
            Save();
            WindowOf(box)?.Reload();
            foreach (var from in files) Icons.Forget(from);
            Refresh();
        });
    }

    /// <summary>"3 items" / "notes.txt", for messages.</summary>
    private static string Count(IReadOnlyList<string> names) =>
        names.Count == 1 ? "\"" + Path.GetFileName(names[0].TrimEnd('\\')) + "\"" : names.Count + " items";

    /// <summary>Moves icons inside a box to a new place in its order (dragging them; the box's order becomes "manual").</summary>
    public void Reorder(Box box, IReadOnlyList<string> names, int index)
    {
        box.Sort = "manual";
        Insert(box, names, index);
        Save();
        WindowOf(box)?.Rebuild();
    }

    private static void Insert(Box box, IReadOnlyList<string> names, int index)
    {
        // forget files that left the folder; the index counts the icons that stay where they are
        box.Items.RemoveAll(n => !File.Exists(n) && !Directory.Exists(n));
        var before = index < 0 || index >= box.Items.Count ? null : box.Items[index];
        box.Items.RemoveAll(n => names.Contains(n, StringComparer.OrdinalIgnoreCase));
        var at = before is null ? box.Items.Count : box.Items.FindIndex(n => string.Equals(n, before, StringComparison.OrdinalIgnoreCase));
        if (at < 0) at = box.Items.Count;
        box.Items.InsertRange(at, names);
    }

    /// <summary>Takes files out of a box back onto the desktop: near <paramref name="near"/>, else next to the box.</summary>
    public void TakeOut(Box box, IReadOnlyList<string> names, POINT? near = null)
    {
        var pins = names.Where(n => box.Pins.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if (pins.Count > 0) Unpin(box, pins);
        var files = names.Where(CanBox).ToList();
        if (files.Count == 0) return;
        var prefer = near is { } p ? NearPoint(p) : NextTo(box);
        Run(() => ShellItems.Transfer(files, Paths.UserDesktop, true), moved =>
        {
            box.Items.RemoveAll(n => files.Contains(n, StringComparer.OrdinalIgnoreCase));
            Record(new UndoStep($"Undo taking {Count(files)} out of \"{box.Title}\"") { Moves = moved });
            Arrived(moved);
            Save();
            WindowOf(box)?.Reload();
            Place([.. moved.Select(m => m.To)], prefer, [.. _windows.Values.Where(w => w.IsVisible).Select(w => w.ShownRect)]);
        });
    }

    /// <summary>Runs a file job off the UI thread (an STA thread, for Windows' dialogs), then <paramref name="then"/> on the UI thread.</summary>
    private void Run<T>(Func<List<T>> job, Action<List<T>> then)
    {
        var thread = new Thread(() =>
        {
            List<T> result;
            try { result = job(); }
            catch (Exception e)
            {
                Log.Write(e, "File job");
                result = [];
            }
            _ui.BeginInvoke(() => then(result));
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
    }

    private Rect NearPoint(POINT p)
    {
        var g = Grid();
        return new Rect(p.X - g.W / 2, p.Y - g.H / 2, g.W, g.H);
    }

    private Rect NextTo(Box box) => new(box.X + box.W + Placement.Gap, box.Y, Grid().W * 2, box.H);

    /// <summary>Gives icons free spots on the desktop, in <paramref name="prefer"/> first, clear of other icons and of <paramref name="avoid"/>.</summary>
    private void Place(IReadOnlyList<string> names, Rect prefer, List<Rect> avoid)
    {
        if (names.Count == 0 || (!View.Connected && !View.Connect())) return;
        var grid = Grid();
        var set = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var taken = Loose().Where(i => !set.Contains(i.Name)).Select(i => Placement.Cell(i.X, i.Y, grid)).Concat(avoid).ToList();
        var spots = Placement.FreeSpots(names.Count, prefer, Areas, taken, grid, View.Area);
        var moves = new Dictionary<string, (int X, int Y)>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < names.Count && i < spots.Count; i++) moves[names[i]] = spots[i];
        MoveOrLater(moves);
    }

    /// <summary>
    /// Removes a box. A desktop box's files go back onto the desktop where the box was, then its (empty) folder goes; a portal's folder
    /// isn't touched.
    /// </summary>
    public void RemoveBox(Box box)
    {
        void Gone()
        {
            Unstack(box, place: false);
            Boxes.Remove(box);
            if (_windows.Remove(box.Id, out var w)) w.Close();
            Save();
        }
        if (!box.Managed)
        {
            Gone();
            return;
        }
        if (box.Pins.Count > 0) Unpin(box, [.. box.Pins]);
        var files = Contents(box.Folder);
        var area = new Rect(box.X, box.Y, box.W, box.H);
        var copy = JsonFile<BoxSet>.Clone(box);
        Run(() => ShellItems.Transfer(files, Paths.UserDesktop, true), moved =>
        {
            Arrived(moved);
            Record(new UndoStep($"Undo removing \"{box.Title}\"") { Moves = moved, Removed = copy });
            var left = Contents(box.Folder);
            if (left.Count > 0)
            {
                // something couldn't move (in use, cancelled): the box stays so nothing is out of sight
                Save();
                WindowOf(box)?.Reload();
                Dialog.Tell(null, $"\"{box.Title}\" stays", $"{left.Count} of its items couldn't go back onto the desktop, so the box stays. Its folder:\n{box.Folder}");
            }
            else
            {
                try { Directory.Delete(box.Folder); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write(e, "Remove box folder"); }
                Gone();
            }
            Place([.. moved.Select(m => m.To)], area, [.. _windows.Values.Where(x => x.IsVisible && x.Box != box).Select(x => x.ShownRect)]);
            Refresh();
        });
    }

    /// <summary>The desktop boxes' folders (the clean-up looks in them too).</summary>
    public List<string> BoxFolders => [.. Boxes.Where(b => b.Managed).Select(b => b.Folder)];

    /// <summary>The files and folders in a folder (desktop.ini, which Windows makes, doesn't count).</summary>
    public static List<string> Contents(string folder)
    {
        try
        {
            return Directory.Exists(folder)
                ? [.. Directory.EnumerateFileSystemEntries(folder).Where(f => !Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))]
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Renames a box; a desktop box's folder follows (when that name is free).</summary>
    public void RenameBox(Box box, string title)
    {
        box.Title = title;
        if (box.Managed && Directory.Exists(box.Folder))
        {
            var parent = Path.GetDirectoryName(box.Folder.TrimEnd('\\')) ?? Paths.Storage;
            var wanted = Path.Combine(parent, Paths.SafeName(title));
            if (!Paths.Same(wanted, box.Folder))
            {
                var target = Paths.Free(parent, Paths.SafeName(title));
                try
                {
                    Directory.Move(box.Folder, target);
                    var old = box.Folder;
                    box.Portal = target;
                    box.Items = [.. box.Items.Select(n => n.StartsWith(old + "\\", StringComparison.OrdinalIgnoreCase) ? target + n[old.Length..] : n)];
                    WindowOf(box)?.PortalChanged();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write(e, "Rename box folder"); }
            }
        }
        Save();
        WindowOf(box)?.ApplyLook();
    }

    /// <summary>A box's look or icon size changed: its window is drawn again.</summary>
    public void Redraw(Box? box = null)
    {
        foreach (var w in _windows.Values.Where(w => box is null || w.Box == box)) w.Rebuild();
    }

    /// <summary>What "Sort my desktop" would do: each file or folder on the desktop with the box it would go in.</summary>
    public List<(ItemInfo Info, string Box)> SortPlan()
    {
        Refresh();
        var items = Loose().Where(i => CanBox(i.Name) && Paths.Same(Path.GetDirectoryName(i.Name) ?? "", Paths.UserDesktop))
            .Select(i => ShellItems.Info(i.Name)).ToList();
        var plan = new List<(ItemInfo, string)>();
        var infos = items.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var (title, names) in Sorter.Plan(items))
            foreach (var n in names) plan.Add((infos[n], title));
        return plan;
    }

    /// <summary>"Sort my desktop": the chosen files and folders move into boxes by what they are (Folders, Apps, Documents, â€¦).</summary>
    public void SortDesktop(IReadOnlyList<(ItemInfo Info, string Box)> chosen)
    {
        if (chosen.Count == 0) return;
        var step = new UndoStep("Undo sorting the desktop");
        Layouts.Snapshot(Capture(""), "Before sorting the desktop");
        var screen = Screens.All().FirstOrDefault(s => s.Primary) ?? Screens.At(0, 0);
        var icon = Store.Current.IconSize;
        // the icons that stay on the desktop keep their places: new boxes go around them
        var moving = new HashSet<string>(chosen.Select(c => c.Info.Name), StringComparer.OrdinalIgnoreCase);
        var grid = Grid();
        var staying = Loose().Where(i => !moving.Contains(i.Name)).Select(i => Placement.Cell(i.X, i.Y, grid)).ToList();
        foreach (var group in chosen.GroupBy(c => c.Box))
        {
            var names = group.Select(c => c.Info.Name).ToList();
            // a box of the same name gets them (sorting again adds to it)
            var existing = Boxes.FirstOrDefault(b => b.Managed && string.Equals(b.Title, group.Key, StringComparison.CurrentCultureIgnoreCase));
            if (existing is not null) { MoveInto(existing, names, step: step); continue; }
            var (dw, dh) = Placement.SizeFor(names.Count, Look.TileW(icon), Look.TileH(icon), Look.Title, Look.Pad);
            var w = (int)Math.Round(dw * screen.Scale);
            var h = (int)Math.Round(dh * screen.Scale);
            var spot = Placement.FreePlace(w, h, screen.Work, [.. _windows.Values.Select(x => x.ShownRect)], staying);
            if (NewBox(group.Key, at: spot, size: (w, h)) is { } made)
            {
                step.MadeBoxes.Add(made.Id);
                MoveInto(made, names, step: step);
            }
        }
    }

    // ---------- hiding everything ----------

    private void OnDoubleClick(POINT p)
    {
        if (!Store.Current.DoubleClickHide) return;
        var window = Native.WindowFromPoint(p);
        if (!View.IsDesktopWindow(window)) return;
        if (window == View.ListView && View.IconsShowing && IconAt(p)) return;
        SetHidden(!Hidden);
    }

    /// <summary>True when an icon of Explorer's is under a screen point (a double-click there opens it, it doesn't hide anything).</summary>
    private bool IconAt(POINT p)
    {
        try
        {
            if (Native.AccessibleObjectFromPoint(p, out var accessible, out var child) == 0)
            {
                if (accessible is not null && Marshal.IsComObject(accessible)) Marshal.ReleaseComObject(accessible);
                if (child is int id && id > 0) return true;
            }
        }
        catch { }
        var grid = Grid();
        return Loose().Any(i => Placement.Cell(i.X, i.Y, grid).Contains(p.X, p.Y));
    }

    public void SetHidden(bool hide)
    {
        if (Hidden == hide) return;
        Hidden = hide;
        if (hide) SetFront(false);
        foreach (var w in _windows.Values)
        {
            if (hide) w.Hide();
            else if (w.Box.Showing) w.Show();
        }
        if (View.Connected || View.Connect())
        {
            if (hide && Store.Current.HideLooseToo && View.IconsShowing)
            {
                View.SetIconsShowing(false);
                Store.Update(x => x.IconsHiddenByUs = true);
            }
            else if (!hide && Store.Current.IconsHiddenByUs)
            {
                View.SetIconsShowing(true);
                Store.Update(x => x.IconsHiddenByUs = false);
            }
        }
        HiddenChanged?.Invoke();
    }

    // ---------- layouts ----------

    /// <summary>The arrangement now: every box and where the desktop's icons are.</summary>
    public Layout Capture(string name) => new()
    {
        Name = name,
        Screens = _screens,
        Boxes = JsonFile<BoxSet>.Clone(Boxes),
        Icons = Loose().GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => new IconSpot(g.First().X, g.First().Y), StringComparer.OrdinalIgnoreCase)
    };

    /// <summary>
    /// Puts a saved arrangement back (a snapshot of the current one is taken first, so this can be undone): where the boxes are and how
    /// they look, and where the desktop's icons are. Files don't move, and no box goes: a box the layout doesn't know stays as it is.
    /// </summary>
    public void Apply(Layout layout)
    {
        Layouts.Snapshot(Capture(""), "Before restoring " + (layout.Name.Length > 0 ? "\"" + layout.Name + "\"" : "a snapshot"));
        var then = JsonFile<BoxSet>.Clone(layout.Boxes);
        // made on other screens: keep every box on these ones
        if (layout.Screens != _screens)
        {
            var areas = Screens.WorkAreas();
            foreach (var b in then)
            {
                var r = Placement.Fit(b.Bounds, areas, _areas);
                (b.X, b.Y, b.W, b.H) = (r.X, r.Y, r.W, r.H);
            }
        }
        foreach (var box in Boxes)
        {
            if (then.FirstOrDefault(b => b.Id == box.Id) is not { } old) continue;
            (box.X, box.Y, box.W, box.H) = (old.X, old.Y, old.W, old.H);
            (box.RolledUp, box.Sort, box.IconSize, box.Color, box.Locked, box.View) = (old.RolledUp, old.Sort, old.IconSize, old.Color, old.Locked, old.View);
            // tabs come back only when their partners are still there
            var partners = old.Stack is not null && Boxes.Any(b => b != box && then.Any(t => t.Id == b.Id && t.Stack == old.Stack));
            (box.Stack, box.TabActive) = partners ? (old.Stack, old.TabActive) : (null, false);
            if (box.Managed && old.Items.Count > 0) box.Items = old.Items;
        }
        Save();
        foreach (var w in _windows.Values)
        {
            if (!Hidden && w.Box.Showing) w.Show();
            else w.Hide();
            w.Rebuild();
        }
        Refresh();
        MoveOrLater(layout.Icons.ToDictionary(kv => kv.Key, kv => (kv.Value.X, kv.Value.Y), StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Removes every box (a snapshot first); desktop boxes' files go back onto the desktop.</summary>
    public void RemoveAll()
    {
        Layouts.Snapshot(Capture(""), "Before removing every box");
        foreach (var box in Boxes.ToList()) RemoveBox(box);
    }

    // ---------- leaving ----------

    /// <summary>TidyDeck is closing: Windows' icons are shown again if TidyDeck hid them (box files stay in their folders).</summary>
    public void Stop()
    {
        _tick?.Stop();
        _soon?.Stop();
        _hook?.Dispose();
        _hook = null;
        StopAutoSort();
        Hotkey(false);
        try { RestoreIcons(View); }
        catch (Exception e) { Log.Write(e, "Show icons"); }
        foreach (var w in _windows.Values.ToList()) w.Close();
        _windows.Clear();
        _messages?.Dispose();
        View.Release();
    }

    /// <summary>"TidyDeck.exe --restore" (and exiting): Windows' desktop icons on again if TidyDeck turned them off.</summary>
    public static void RestoreIcons(DesktopView? view = null)
    {
        if (!Store.Current.IconsHiddenByUs) return;
        var v = view ?? new DesktopView();
        if (v.Connected || v.Connect()) v.SetIconsShowing(true);
        Store.Update(x => x.IconsHiddenByUs = false);
        if (view is null) v.Release();
    }

    /// <summary>A new folder in a folder ("New folder", "New folder (2)", â€¦); its path.</summary>
    public static string NewFolder(string parent)
    {
        var path = Paths.Free(parent, "New folder");
        Directory.CreateDirectory(path);
        return path;
    }
}

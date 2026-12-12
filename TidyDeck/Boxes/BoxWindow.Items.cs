using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TidyDeck.Services;
using TidyDeck.Shell;

namespace TidyDeck.Boxes;

/// <summary>
/// One item in a box: as an icon (its picture and name, two lines at most) or as a line of a list (a small picture, the name, its
/// date and size); highlighted when the mouse is over it or it's selected.
/// </summary>
internal sealed class Tile : Border
{
    public const int ListIcon = 20;

    public string Item { get; }
    public ItemInfo Info { get; set; }
    public bool IsList { get; }
    public readonly Image Picture = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    public readonly TextBlock Label = new()
    {
        FontSize = 12,
        Foreground = Brushes.White,
        TextTrimming = TextTrimming.CharacterEllipsis,
        IsHitTestVisible = false,
        Effect = BoxWindow.TextShadow
    };
    private readonly TextBlock? _detail;
    private bool _selected, _hover;

    private static readonly Brush HoverBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush SelectedBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x66, 0x5B, 0x8C, 0xFF)));
    private static readonly Brush SelectedEdge = Frozen(new SolidColorBrush(Color.FromArgb(0xB0, 0x8F, 0xB0, 0xFF)));
    private static readonly Brush DetailBrush = Frozen(new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)));

    private static Brush Frozen(Brush b)
    {
        b.Freeze();
        return b;
    }

    public Tile(ItemInfo info, int icon, bool list)
    {
        Item = info.Name;
        Info = info;
        IsList = list;
        CornerRadius = new CornerRadius(list ? 4 : 6);
        BorderThickness = new Thickness(1);
        BorderBrush = Brushes.Transparent;
        Background = Brushes.Transparent;
        Margin = new Thickness(1);
        if (list)
        {
            Padding = new Thickness(4, 2, 6, 2);
            Picture.Width = Picture.Height = ListIcon;
            Label.Margin = new Thickness(8, 0, 8, 0);
            Label.VerticalAlignment = VerticalAlignment.Center;
            _detail = new TextBlock { FontSize = 11, Foreground = DetailBrush, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Effect = BoxWindow.TextShadow };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(Label, 1);
            Grid.SetColumn(_detail, 2);
            row.Children.Add(Picture);
            row.Children.Add(Label);
            row.Children.Add(_detail);
            Child = row;
        }
        else
        {
            Padding = new Thickness(2, 5, 2, 4);
            Label.TextAlignment = TextAlignment.Center;
            Label.TextWrapping = TextWrapping.Wrap;
            Label.Margin = new Thickness(2, 4, 2, 0);
            var stack = new StackPanel();
            stack.Children.Add(Picture);
            stack.Children.Add(Label);
            Child = stack;
            Resize(icon);
        }
        SetLabel(info);
        ToolTipService.SetInitialShowDelay(this, 900);
        MouseEnter += (_, _) => { _hover = true; Paint(); };
        MouseLeave += (_, _) => { _hover = false; Paint(); };
    }

    public void Resize(int icon)
    {
        if (IsList) return;
        Width = Look.TileW(icon) - 2;
        Height = Look.TileH(icon) - 2;
        Picture.Width = Picture.Height = icon;
        Label.MaxHeight = 34;   // two lines
    }

    public void SetLabel(ItemInfo info)
    {
        Info = info;
        Label.Text = info.Display;
        ToolTip = info.IsVirtual ? info.Display : info.Display + "\n" + info.Path;
        if (_detail is not null)
            _detail.Text = info.IsVirtual ? "" : info.Modified.ToString("d MMM yyyy") + (info.IsFolder ? "" : " · " + Junk.Size(info.Size));
        System.Windows.Automation.AutomationProperties.SetName(this, info.Display);
    }

    public bool Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            Paint();
        }
    }

    private void Paint()
    {
        Background = _selected ? SelectedBrush : _hover ? HoverBrush : Brushes.Transparent;
        BorderBrush = _selected ? SelectedEdge : Brushes.Transparent;
        // a selected icon shows its whole name, like Explorer
        if (!IsList) Label.MaxHeight = _selected ? double.PositiveInfinity : 34;
        Panel.SetZIndex(this, _selected ? 1 : 0);
    }

    /// <summary>Swaps the name for a text box (renaming).</summary>
    public TextBox Edit(string text)
    {
        var box = new TextBox
        {
            Text = text,
            FontSize = 12,
            Padding = new Thickness(2),
            TextWrapping = IsList ? TextWrapping.NoWrap : TextWrapping.Wrap,
            TextAlignment = IsList ? TextAlignment.Left : TextAlignment.Center,
            Margin = IsList ? new Thickness(6, 0, 6, 0) : new Thickness(0, 4, 0, 0),
            MaxHeight = 64
        };
        Ui.AutomationName(box, "New name");
        var parent = (Panel)Label.Parent;
        Grid.SetColumn(box, Grid.GetColumn(Label));
        Label.Visibility = Visibility.Collapsed;
        parent.Children.Add(box);
        return box;
    }

    public void EndEdit(TextBox box)
    {
        ((Panel)Label.Parent).Children.Remove(box);
        Label.Visibility = Visibility.Visible;
    }
}

internal sealed partial class BoxWindow
{
    private readonly Dictionary<string, Tile> _tiles = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _shown = [];
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);
    private string? _anchor;

    /// <summary>A portal's folder shown now (its own, or a folder inside it).</summary>
    private string? _folder;
    private FileSystemWatcher? _watch;
    private System.Windows.Threading.DispatcherTimer? _reload;

    /// <summary>What's in the folder shown now (and a desktop box's pinned Windows icons), before searching.</summary>
    private List<ItemInfo> _items = [];

    /// <summary>Item details by path, kept while the file doesn't change (reading them again is the slow part of a reload).</summary>
    private readonly Dictionary<string, (DateTime Stamp, long Size, ItemInfo Info)> _infos = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The items showing now, in order (after searching).</summary>
    public IReadOnlyList<string> Shown => _shown;

    /// <summary>Reads the box's folder again (after TidyDeck moved files in or out).</summary>
    public void Reload() => LoadFolder();

    /// <summary>Draws the box again from scratch (a new icon size, look, view or sort).</summary>
    public void Rebuild()
    {
        _tiles.Clear();
        _infos.Clear();
        ApplyLook();
        LoadFolder();
        Place();
    }

    /// <summary>The search changed: show only what matches (the title follows in <see cref="ApplyLook"/>).</summary>
    public void ApplyFilter() => ShowItems();

    private bool AtHome => Paths.Same(_folder ?? "", Box.Folder);

    private void ShowItems()
    {
        var filter = _desk.Filter;
        var items = filter.Length == 0 ? _items : [.. _items.Where(i => i.Display.Contains(filter, StringComparison.CurrentCultureIgnoreCase))];
        var ordered = Sorter.Order(items, Box.Sort);
        if (Box.Sort == "manual" && Box.Managed && AtHome)
        {
            // the order icons were put in / dragged to; new ones (saved here by another program) at the end, by name
            var at = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < Box.Items.Count; i++) at.TryAdd(Box.Items[i], i);
            ordered = [.. items.OrderBy(i => at.GetValueOrDefault(i.Name, int.MaxValue)).ThenBy(i => i.Display, StringComparer.CurrentCultureIgnoreCase)];
        }
        var keep = new HashSet<string>(_items.Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _tiles.Keys.Where(k => !keep.Contains(k)).ToList()) _tiles.Remove(gone);
        _selected.RemoveWhere(n => !keep.Contains(n));

        var list = Box.IsList;
        var panel = list ? (Panel)_list : _panel;
        _scroll.Content = panel;
        panel.Children.Clear();
        var icon = list ? Tile.ListIcon : Look.IconOf(Box);
        var pixels = (int)Math.Round(icon * Math.Max(1, Scale));
        foreach (var info in ordered)
        {
            if (!_tiles.TryGetValue(info.Name, out var tile) || tile.IsList != list)
            {
                tile = new Tile(info, icon, list);
                _tiles[info.Name] = tile;
            }
            else if (!ReferenceEquals(tile.Info, info)) tile.SetLabel(info);
            if (tile.Picture.Source is null || !ReferenceEquals(tile.Info, info))
            {
                var target = tile;
                var picture = Icons.Get(info.Name, pixels, img => { if (img is not null) target.Picture.Source = img; });
                if (picture is not null) tile.Picture.Source = picture;
            }
            tile.Selected = _selected.Contains(info.Name);
            panel.Children.Add(tile);
        }
        _shown = [.. ordered.Select(i => i.Name)];
        _empty.Text = filter.Length > 0 ? $"Nothing here matches \"{filter}\""
            : !Directory.Exists(_folder) ? "This folder isn't there any more:\n" + _folder
            : Box.Managed && AtHome ? "Drag files here" : "This folder is empty";
        _empty.Visibility = _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- the folder ----------

    private void LoadFolder()
    {
        if (_folder is null) return;
        var items = new List<ItemInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Directory.Exists(_folder))
            {
                var hidden = ShellItems.ShowHidden();
                foreach (var entry in new DirectoryInfo(_folder).EnumerateFileSystemInfos())
                {
                    if (!hidden && (entry.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    if (entry.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    var size = entry is FileInfo f ? f.Length : 0;
                    if (!_infos.TryGetValue(entry.FullName, out var known) || known.Stamp != entry.LastWriteTimeUtc || known.Size != size)
                    {
                        known = (entry.LastWriteTimeUtc, size, ShellItems.Info(entry.FullName));
                        _infos[entry.FullName] = known;
                    }
                    items.Add(known.Info);
                    seen.Add(entry.FullName);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write(e, "Box folder " + _folder); }
        // Windows' own icons kept in this box
        if (Box.Managed && AtHome)
            foreach (var pin in Box.Pins)
            {
                if (!_infos.TryGetValue(pin, out var known)) _infos[pin] = known = (DateTime.MinValue, 0, ShellItems.Info(pin));
                items.Add(known.Info);
                seen.Add(pin);
            }
        foreach (var gone in _infos.Keys.Where(k => !seen.Contains(k)).ToList()) _infos.Remove(gone);
        _items = items;
        ShowItems();
        WatchFolder();
    }

    private void WatchFolder()
    {
        if (_watch is not null && Paths.Same(_watch.Path, _folder ?? "")) return;
        _watch?.Dispose();
        _watch = null;
        if (_folder is null || !Directory.Exists(_folder)) return;
        try
        {
            _watch = new FileSystemWatcher(_folder) { IncludeSubdirectories = false, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Attributes };
            FileSystemEventHandler changed = (_, _) => Dispatcher.BeginInvoke(ReloadSoon);
            _watch.Created += changed;
            _watch.Deleted += changed;
            _watch.Changed += changed;
            _watch.Renamed += (_, e) => Dispatcher.BeginInvoke(() =>
            {
                if (_selected.Remove(e.OldFullPath)) _selected.Add(e.FullPath);
                Icons.Forget(e.OldFullPath);
                ReloadSoon();
            });
            _watch.EnableRaisingEvents = true;
        }
        catch (Exception e) { Log.Write(e, "Watch portal " + _folder); }
    }

    /// <summary>Changes in the folder come in bursts: one reload a moment after the last.</summary>
    private void ReloadSoon()
    {
        _reload ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _reload.Stop();
        _reload.Tick -= ReloadTick;
        _reload.Tick += ReloadTick;
        _reload.Start();
    }

    private void ReloadTick(object? sender, EventArgs e)
    {
        _reload?.Stop();
        if (_renaming is null) LoadFolder();
    }

    private void Navigate(string folder)
    {
        _folder = folder;
        _selected.Clear();
        _anchor = null;
        _tiles.Clear();
        ApplyLook();
        LoadFolder();
        _scroll.ScrollToTop();
    }

    private void GoBack()
    {
        if (_folder is null || Box.Portal is null || Paths.Same(_folder, Box.Portal)) return;
        var parent = Path.GetDirectoryName(_folder.TrimEnd('\\'));
        Navigate(parent is null || !parent.StartsWith(Box.Portal.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ? Box.Portal : parent);
    }

    /// <summary>The portal now shows another folder (Change folder…).</summary>
    public void PortalChanged()
    {
        _folder = Box.Portal;
        _tiles.Clear();
        _selected.Clear();
        _watch?.Dispose();
        _watch = null;
        Rebuild();
    }

    /// <summary>Where files dropped or pasted on this box go: the desktop, or the folder the portal shows.</summary>
    public string TargetFolder => _folder ?? Box.Folder;

    // ---------- selecting and opening ----------

    private Tile? TileAt(object source) => source is DependencyObject d ? FindParent<Tile>(d) : null;

    private List<string> Selection() => [.. _shown.Where(_selected.Contains)];

    private void Select(IEnumerable<string> names, bool add = false)
    {
        if (!add) _selected.Clear();
        foreach (var n in names) _selected.Add(n);
        foreach (var (name, tile) in _tiles) tile.Selected = _selected.Contains(name);
    }

    private Point _downAt;
    private string? _downOn;
    private bool _selectOnUp;

    private void OnBodyDown(object sender, MouseButtonEventArgs e)
    {
        Activate();
        Focus();
        var tile = TileAt(e.OriginalSource);
        if (tile is null)
        {
            if (_renaming is null) Select([]);
            _downOn = null;
            return;
        }
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (e.ClickCount == 2)
        {
            Open([tile.Item], ctrl);
            _downOn = null;
            e.Handled = true;
            return;
        }
        _selectOnUp = false;
        if (ctrl)
        {
            if (!_selected.Remove(tile.Item)) _selected.Add(tile.Item);
            Select(_selected.ToList());
            _anchor = tile.Item;
        }
        else if (shift && _anchor is not null && _shown.Contains(_anchor))
        {
            var a = _shown.IndexOf(_anchor);
            var b = _shown.IndexOf(tile.Item);
            Select(_shown.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1));
        }
        else if (!_selected.Contains(tile.Item))
        {
            Select([tile.Item]);
            _anchor = tile.Item;
        }
        else _selectOnUp = true;   // one of several selected: only it stays selected on release, unless the click starts a drag
        _downOn = tile.Item;
        _downAt = e.GetPosition(this);
        e.Handled = true;
    }

    private void OnBodyUp(object sender, MouseButtonEventArgs e)
    {
        if (_selectOnUp && _downOn is not null)
        {
            Select([_downOn]);
            _anchor = _downOn;
        }
        _selectOnUp = false;
        _downOn = null;
    }

    private void OnBodyMove(object sender, MouseEventArgs e)
    {
        if (_downOn is null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        if (Math.Abs(p.X - _downAt.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - _downAt.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        var on = _downOn;
        _downOn = null;
        _selectOnUp = false;
        if (!_selected.Contains(on)) Select([on]);
        StartDrag(Selection());
    }

    /// <summary>Opens items like Explorer; in a portal a folder opens inside the box (Ctrl opens it in Explorer).</summary>
    private void Open(IReadOnlyList<string> names, bool inExplorer = false)
    {
        if (names.Count == 1 && Box.IsPortal && !inExplorer && Directory.Exists(names[0]))
        {
            Navigate(names[0]);
            return;
        }
        ShellItems.Open(names, Handle);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (_renaming is not null) return;
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var selection = Selection();
        var filter = _desk.Filter;
        switch (e.Key)
        {
            case Key.Enter when selection.Count == 0 && filter.Length > 0:
            {
                // searching: Enter opens the only match (in any box)
                var matches = _desk.Matches();
                if (matches.Count == 1) matches[0].Window.OpenItem(matches[0].Item);
                break;
            }
            case Key.Enter when selection.Count > 0:
                Open(selection, ctrl);
                break;
            case Key.Z when ctrl:
                _desk.Undo();
                break;
            case Key.Back when filter.Length > 0:
                _desk.SetFilter(filter[..^1]);
                break;
            case Key.Escape when filter.Length > 0:
                _desk.SetFilter("");
                break;
            case Key.Escape when _desk.Front && _selected.Count == 0:
                _desk.SetFront(false);
                break;
            case Key.F2 when selection.Count > 0:
                BeginRename(selection[0]);
                break;
            case Key.Delete when selection.Any(n => !DesktopIcons.IsVirtual(n)):
                ShellItems.Verb(Handle, [.. selection.Where(n => !DesktopIcons.IsVirtual(n))], "delete");
                break;
            case Key.A when ctrl:
                Select(_shown);
                break;
            case Key.C when ctrl && selection.Count > 0:
                ShellItems.Verb(Handle, selection, "copy");
                break;
            case Key.X when ctrl && selection.Count > 0:
                ShellItems.Verb(Handle, selection, "cut");
                break;
            case Key.V when ctrl:
                Paste();
                break;
            case Key.Escape:
                Select([]);
                break;
            case Key.Back when Box.IsPortal:
                GoBack();
                break;
            case Key.F5:
                LoadFolder();
                break;
            case Key.Left or Key.Right or Key.Up or Key.Down when _shown.Count > 0:
            {
                var at = _anchor is not null && _shown.Contains(_anchor) ? _shown.IndexOf(_anchor) : -1;
                var columns = Box.IsList ? 1 : Math.Max(1, (int)(_panel.ActualWidth / Look.TileW(Look.IconOf(Box))));
                var to = at < 0 ? 0 : e.Key switch
                {
                    Key.Left => at - 1,
                    Key.Right => at + 1,
                    Key.Up => at - columns,
                    _ => at + columns
                };
                to = Math.Clamp(to, 0, _shown.Count - 1);
                _anchor = _shown[to];
                Select([_anchor]);
                _tiles[_anchor].BringIntoView();
                break;
            }
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>Typing searches every box.</summary>
    private void OnTyped(object sender, TextCompositionEventArgs e)
    {
        if (_renaming is not null || e.Text.Length == 0 || char.IsControl(e.Text[0])) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
        _desk.SetFilter(_desk.Filter + e.Text);
        e.Handled = true;
    }

    /// <summary>Opens one item of this box (a search's only match).</summary>
    public void OpenItem(string name) => Open([name]);

    // ---------- renaming ----------

    private Tile? _renaming;

    public void BeginRename(string name)
    {
        if (!_tiles.TryGetValue(name, out var tile) || ShellItems.EditingName(name) is not { } editing) return;
        _renaming = tile;
        Activate();
        var box = tile.Edit(editing);
        var done = false;
        void Finish(bool keep)
        {
            if (done) return;
            done = true;
            tile.EndEdit(box);
            _renaming = null;
            if (!keep || box.Text.Trim() == editing) return;
            try
            {
                var renamed = ShellItems.Rename(name, box.Text);
                Icons.Forget(name);
                var i = Box.Items.FindIndex(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
                if (i >= 0)
                {
                    Box.Items[i] = renamed;
                    _desk.Save();
                }
                _selected.Remove(name);
                _selected.Add(renamed);
                LoadFolder();
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Dialog.Tell(null, "Can't rename it", e.Message);
            }
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Finish(true); e.Handled = true; }
            else if (e.Key == Key.Escape) { Finish(false); e.Handled = true; }
        };
        box.LostKeyboardFocus += (_, _) => Finish(true);
        box.Loaded += (_, _) =>
        {
            box.Focus();
            // the name without its extension, like Explorer
            var dot = Directory.Exists(name) ? -1 : editing.LastIndexOf('.');
            box.Select(0, dot > 0 ? dot : editing.Length);
        };
    }

    // ---------- right-click ----------

    private void OnBodyRightUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var tile = TileAt(e.OriginalSource);
        if (tile is null)
        {
            Select([]);
            ShowBoxMenu(null);
            return;
        }
        if (!_selected.Contains(tile.Item))
        {
            Select([tile.Item]);
            _anchor = tile.Item;
        }
        var names = Selection();
        Native.GetCursorPos(out var at);
        var ours = new List<MenuEntry>();
        if (names.All(n => Desk.CanBox(n) || Box.Pins.Contains(n, StringComparer.OrdinalIgnoreCase)))
        {
            if (Box.Managed && AtHome)
                ours.Add(new MenuEntry("Take out onto the desktop", () => _desk.TakeOut(Box, names)));
            var others = _desk.Boxes.Where(b => b.Managed && b != Box).ToList();
            var moves = others.Select(b => new MenuEntry(b.Title, () => _desk.MoveInto(b, names))).ToList();
            moves.Add(new MenuEntry("New box", () => _desk.NewBox("New box", names)));
            ours.Add(new MenuEntry("Move to box", null, moves));
        }
        if (names.Count == 1 && Directory.Exists(names[0]))
            ours.Add(new MenuEntry("Open in the box", () => Navigate(names[0])));
        _menuOpen = true;
        try
        {
            ShellItems.ContextMenu(Handle, names, at, ours, verb =>
            {
                if (!string.Equals(verb, "rename", StringComparison.OrdinalIgnoreCase)) return false;
                Dispatcher.BeginInvoke(() => BeginRename(names[0]));
                return true;
            });
        }
        finally { _menuOpen = false; }
    }

    // ---------- pasting, new folders ----------

    private void Paste()
    {
        try
        {
            if (!Clipboard.ContainsFileDropList()) return;
            var files = Clipboard.GetFileDropList().Cast<string>().ToList();
            var move = Clipboard.GetData("Preferred DropEffect") is MemoryStream effect && effect.Length >= 4 && (new BinaryReader(effect).ReadInt32() & 2) != 0;
            Bring(files, move);
            if (move) Clipboard.Clear();
        }
        catch (Exception e) { Log.Write(e, "Paste"); }
    }

    /// <summary>Copies or moves files into the folder this box shows (with Windows' dialogs, off the UI thread).</summary>
    private void Bring(IReadOnlyList<string> files, bool move, int index = -1)
    {
        if (Box.Managed && Paths.Same(TargetFolder, Box.Folder))
        {
            _desk.MoveInto(Box, files, index, copy: !move);
            return;
        }
        var folder = TargetFolder;
        var thread = new Thread(() =>
        {
            var done = ShellItems.Transfer(files, folder, move);
            Dispatcher.BeginInvoke(() =>
            {
                LoadFolder();
            });
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
    }

    private void NewFolderHere()
    {
        try
        {
            var path = Desk.NewFolder(TargetFolder);
            if (Box.Managed) { Box.Items.Add(path); _desk.Save(); }
            // Explorer needs a moment to show it
            var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            wait.Tick += (_, _) =>
            {
                wait.Stop();
                LoadFolder();
                Select([path]);
                BeginRename(path);
            };
            wait.Start();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Dialog.Tell(null, "Can't make a folder", e.Message);
        }
    }
}

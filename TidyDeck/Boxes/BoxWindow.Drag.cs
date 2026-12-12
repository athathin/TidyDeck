using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using TidyDeck.Services;
using TidyDeck.Shell;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;
using DataObject = System.Windows.DataObject;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;

namespace TidyDeck.Boxes;

internal sealed partial class BoxWindow
{
    private static (BoxWindow From, List<string> Names)? Dragging => Desk.Dragging;

    // ---------- dragging icons out ----------

    private void StartDrag(List<string> names)
    {
        if (names.Count == 0) return;
        // Windows' own icons (Recycle Bin, …) only move between boxes or back onto the desktop: Explorer would make shortcuts of them
        var pins = names.Any(DesktopIcons.IsVirtual);
        System.Windows.IDataObject data;
        if (pins) data = new DataObject(PinFormat, string.Join("\n", names));
        else if (ShellItems.DataObject(names) is { } com)
        {
            DragImage(com, names[0]);
            data = new DataObject(com);
        }
        else return;
        Desk.Dragging = (this, names);
        DragDropEffects result;
        try
        {
            result = DragDrop.DoDragDrop(this, data, pins ? DragDropEffects.Move : DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
        catch (Exception e)
        {
            Log.Write(e, "Drag");
            return;
        }
        finally
        {
            Desk.Dragging = null;
            _dropHelper?.DragLeave();
        }
        Native.GetCursorPos(out var p);
        var onDesktop = _desk.View.IsDesktopWindow(Native.WindowFromPoint(p));
        if (onDesktop)
        {
            // dropped on the desktop: Explorer moved the files there itself (at the drop point); auto-sort leaves them there
            foreach (var n in names.Where(n => !DesktopIcons.IsVirtual(n))) _desk.LeaveAlone(Path.Combine(Paths.UserDesktop, Path.GetFileName(n.TrimEnd('\\'))));
            if (pins) _desk.TakeOut(Box, [.. names.Where(DesktopIcons.IsVirtual)]);
        }
        if (result != DragDropEffects.None || onDesktop) LoadFolder();
    }

    /// <summary>The drag format of Windows' own icons dragged out of a box (only TidyDeck reads it).</summary>
    private const string PinFormat = "TidyDeck.Pins";

    /// <summary>Windows' drag picture: the first icon (Windows adds the count when there are more).</summary>
    private void DragImage(ComDataObject com, string first)
    {
        if (!_tiles.TryGetValue(first, out var tile) || tile.Picture.Source is not BitmapSource picture) return;
        IntPtr bitmap = IntPtr.Zero;
        try
        {
            var helper = (IDragSourceHelper2)new DragDropHelper();
            helper.SetFlags(1);   // DSH_ALLOWDROPDESCRIPTIONTEXT
            bitmap = Icons.ToHBitmap(picture, out var w, out var h);
            if (bitmap == IntPtr.Zero) return;
            var image = new SHDRAGIMAGE
            {
                sizeDragImage = new SIZE { cx = w, cy = h },
                ptOffset = new POINT(w / 2, h - 4),
                hbmpDragImage = bitmap,
                crColorKey = unchecked((int)0xFFFFFFFF)
            };
            if (helper.InitializeFromBitmap(ref image, com) == 0) bitmap = IntPtr.Zero;   // the helper owns it now
        }
        catch (Exception e) { Log.Write(e, "Drag image"); }
        finally
        {
            if (bitmap != IntPtr.Zero) Native.DeleteObject(bitmap);
        }
    }

    // ---------- dropping on a box ----------

    private IDropTargetHelper? _dropHelper;

    private sealed record DropPlan(DragDropEffects Effect, int Picture, string Message, Action<int> Do);

    /// <summary>What a drop here would do (null = nothing).</summary>
    private DropPlan? Plan(DragEventArgs e)
    {
        var ctrl = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
        var shift = (e.KeyStates & DragDropKeyStates.ShiftKey) != 0;
        if (Dragging is { } drag && drag.From == this)
            return Box.Managed && Paths.Same(TargetFolder, Box.Folder) && drag.Names.All(n => Paths.Same(Path.GetDirectoryName(n) ?? "", Box.Folder))
                ? new DropPlan(DragDropEffects.Move, 2, "Move here", i => _desk.Reorder(Box, drag.Names, i))
                : null;

        var home = Box.Managed && Paths.Same(TargetFolder, Box.Folder);
        // Windows' own icons (Recycle Bin, This PC, …), from the desktop or another box: kept in a desktop box
        var virtuals = e.Data.GetDataPresent(PinFormat)
            ? ((e.Data.GetData(PinFormat) as string) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList()
            : ShellNames(e.Data).Where(DesktopIcons.IsVirtual).ToList();
        if (virtuals.Count > 0)
            return home ? new DropPlan(DragDropEffects.Move, 2, "Put in %1", _ => _desk.Pin(Box, virtuals)) : null;

        var files = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] ?? [] : [];
        if (files.Length == 0) return null;
        var folder = TargetFolder;
        var outside = files.Where(f => !Paths.Same(Path.GetDirectoryName(f.TrimEnd('\\')) ?? "", folder)).ToList();
        if (outside.Count == 0) return null;
        // from the desktop or another box: always a move (that's what putting it in a box means); else like Explorer
        var fromDesk = outside.All(f => Paths.OnDesktop(f) || _desk.BoxOf(f) is not null);
        var move = !ctrl && (fromDesk || ShellItems.MoveByDefault(outside, folder, ctrl, shift));
        var verb = move ? "Move to %1" : "Copy to %1";
        // TidyDeck does the move itself: Windows is told "copy", so the program it came from never deletes anything
        return new DropPlan(DragDropEffects.Copy, move ? 2 : 1, verb, i => Bring(outside, move, i));
    }

    /// <summary>The items in Windows' own list of dragged things (also This PC, Recycle Bin, … which have no file path).</summary>
    private static List<string> ShellNames(System.Windows.IDataObject data)
    {
        var names = new List<string>();
        try
        {
            if (!data.GetDataPresent("Shell IDList Array") || data.GetData("Shell IDList Array") is not MemoryStream stream) return names;
            var bytes = stream.ToArray();
            var count = BitConverter.ToInt32(bytes, 0);
            if (count <= 0 || count > 10000) return names;
            var block = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, block, bytes.Length);
                var parent = block + BitConverter.ToInt32(bytes, 4);
                for (var i = 1; i <= count; i++)
                {
                    var child = block + BitConverter.ToInt32(bytes, 4 + i * 4);
                    var full = Native.ILCombine(parent, child);
                    if (full == IntPtr.Zero) continue;
                    try
                    {
                        if (Native.SHGetNameFromIDList(full, Native.SIGDN_DESKTOPABSOLUTEPARSING, out var name) == 0) names.Add(name);
                    }
                    finally { Native.ILFree(full); }
                }
            }
            finally { Marshal.FreeHGlobal(block); }
        }
        catch (Exception e) { Log.Write(e, "Dragged items"); }
        return names;
    }

    /// <summary>Where in the box's order a drop at the mouse goes: before the icon under it (or the end).</summary>
    private int DropIndex(DragEventArgs e)
    {
        var hit = TileAt(InputHitTest(e.GetPosition(this)) ?? this);
        if (hit is null || !Box.Managed) return -1;
        // in the box's own list (icons not on the desktop now count too)
        return Box.Items.FindIndex(n => string.Equals(n, hit.Item, StringComparison.OrdinalIgnoreCase));
    }

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        _peekClose.Stop();
        if (Box.RolledUp) Peek(true);
        var plan = Plan(e);
        e.Effects = plan?.Effect ?? DragDropEffects.None;
        e.Handled = true;
        Highlight(plan is not null);
        try
        {
            _dropHelper ??= (IDropTargetHelper)new DragDropHelper();
            Native.GetCursorPos(out var p);
            if (e.Data is ComDataObject com)
            {
                Describe(com, plan);
                _dropHelper.DragEnter(Handle, com, ref p, (int)e.Effects);
            }
        }
        catch { }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        HoverTab(TabAt(InputHitTest(e.GetPosition(this))));
        var plan = Plan(e);
        e.Effects = plan?.Effect ?? DragDropEffects.None;
        e.Handled = true;
        try
        {
            Native.GetCursorPos(out var p);
            if (e.Data is ComDataObject com) Describe(com, plan);
            _dropHelper?.DragOver(ref p, (int)e.Effects);
        }
        catch { }
    }

    /// <summary>Dragging over another tab for a moment shows it (to drop in that box).</summary>
    private void HoverTab(Box? tab)
    {
        if (tab is null || tab == Box)
        {
            _tabTimer?.Stop();
            _hoverTab = null;
            return;
        }
        if (_hoverTab == tab) return;
        _hoverTab = tab;
        _tabTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _tabTimer.Stop();
        _tabTimer.Tick -= TabTick;
        _tabTimer.Tick += TabTick;
        _tabTimer.Start();
    }

    private Box? _hoverTab;
    private System.Windows.Threading.DispatcherTimer? _tabTimer;

    private void TabTick(object? sender, EventArgs e)
    {
        _tabTimer?.Stop();
        if (_hoverTab is { } tab) _desk.SwitchTab(tab);
        _hoverTab = null;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        HoverTab(null);
        Highlight(false);
        try
        {
            if (e.Data is ComDataObject com) Describe(com, null);
            _dropHelper?.DragLeave();
        }
        catch { }
        if (_peeking) _peekClose.Start();
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        Highlight(false);
        var plan = Plan(e);
        e.Effects = plan?.Effect ?? DragDropEffects.None;
        e.Handled = true;
        try
        {
            Native.GetCursorPos(out var p);
            if (e.Data is ComDataObject com) _dropHelper?.Drop(com, ref p, (int)e.Effects);
        }
        catch { }
        if (plan is null) return;
        var index = DropIndex(e);
        // after the drag is over (Explorer is still waiting on this call)
        Dispatcher.BeginInvoke(() => plan.Do(index));
        if (_peeking) _peekClose.Start();
    }

    private void Highlight(bool on)
    {
        _frame.BorderThickness = new Thickness(on ? 2 : 1);
        if (on) _frame.BorderBrush = Ui.R("Accent");
        else ApplyLook();
    }

    /// <summary>The words Windows shows under the dragged picture ("Put in Games"); none = Windows' own.</summary>
    private void Describe(ComDataObject com, DropPlan? plan)
    {
        const int size = 4 + 260 * 2 * 2;
        var block = Marshal.AllocHGlobal(size);
        try
        {
            var bytes = new byte[size];
            BitConverter.GetBytes(plan?.Picture ?? -1).CopyTo(bytes, 0);
            if (plan is not null)
            {
                System.Text.Encoding.Unicode.GetBytes(plan.Message).CopyTo(bytes, 4);
                System.Text.Encoding.Unicode.GetBytes(Box.Title.Length > 200 ? Box.Title[..200] : Box.Title).CopyTo(bytes, 4 + 520);
            }
            Marshal.Copy(bytes, 0, block, size);
            var format = new FORMATETC
            {
                cfFormat = (short)DataFormats.GetDataFormat("DropDescription").Id,
                dwAspect = DVASPECT.DVASPECT_CONTENT,
                lindex = -1,
                tymed = TYMED.TYMED_HGLOBAL
            };
            var medium = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = block };
            com.SetData(ref format, ref medium, true);
            block = IntPtr.Zero;   // the data object owns it now
        }
        catch { }
        finally
        {
            if (block != IntPtr.Zero) Marshal.FreeHGlobal(block);
        }
    }

    // ---------- the box's own menu ----------

    private static readonly (string Name, string? Hex)[] Colors =
    [
        ("Default", null), ("Charcoal", "#101218"), ("Slate", "#334155"), ("Blue", "#1E3A8A"), ("Teal", "#0F766E"),
        ("Green", "#166534"), ("Purple", "#5B21B6"), ("Pink", "#9D174D"), ("Red", "#991B1B"), ("Amber", "#92400E"), ("White", "#F1F5F9")
    ];

    private static readonly (string Name, string Key)[] Sorts =
        [("By hand (drag to arrange)", "manual"), ("Name", "name"), ("Type", "type"), ("Date modified", "date"), ("Size", "size")];

    private static readonly (string Name, int Size)[] Sizes = [("Same as every box", 0), ("Small", 32), ("Medium", 48), ("Large", 64), ("Extra large", 96)];

    private void ShowBoxMenu(UIElement? under)
    {
        var menu = new ContextMenu();
        MenuItem Tick(string label, bool on, Action click)
        {
            var item = Ui.Item(label, click, on ? G.Check : null);
            return item;
        }

        if (_desk.UndoText is { } undo)
        {
            menu.Items.Add(Ui.Item(undo, _desk.Undo, G.Restore, "Ctrl+Z"));
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(Ui.Item("New box", () => _desk.NewBox("New box"), G.Add));
        menu.Items.Add(Ui.Item("New folder portal…", () => App.Current.NewPortal(), G.Portal));
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("Paste", Paste, null, "Ctrl+V", Clipboard.ContainsFileDropList()));
        menu.Items.Add(Ui.Item("New folder", NewFolderHere, G.Folder));
        menu.Items.Add(Ui.Item("Open the folder", () => ShellItems.Open([TargetFolder], Handle), G.Open));
        if (Box.IsPortal) menu.Items.Add(Ui.Item("Show another folder…", ChangePortal, G.Portal));
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("Rename the box…", RenameBox, G.Rename));

        var sort = Ui.Item("Sort", () => { }, G.Sort);
        foreach (var (name, key) in Sorts.Where(s => !Box.IsPortal || s.Key != "manual"))
            sort.Items.Add(Tick(name, Box.Sort == key, () => { Box.Sort = key; _desk.Save(); Rebuild(); }));
        menu.Items.Add(sort);

        var view = Ui.Item("View", () => { }, null);
        view.Items.Add(Tick("Icons", !Box.IsList, () => { Box.View = "icons"; _desk.Save(); Rebuild(); }));
        view.Items.Add(Tick("List (with dates and sizes)", Box.IsList, () => { Box.View = "list"; _desk.Save(); Rebuild(); }));
        menu.Items.Add(view);

        var size = Ui.Item("Icon size", () => { }, null);
        foreach (var (name, px) in Sizes)
            size.Items.Add(Tick(name, Box.IconSize == px, () => { Box.IconSize = px; _desk.Save(); Rebuild(); }));
        menu.Items.Add(size);

        var color = Ui.Item("Color", () => { }, null);
        foreach (var (name, hex) in Colors)
            color.Items.Add(Tick(name, Box.Color == hex, () => { Box.Color = hex; _desk.Save(); ApplyLook(); }));
        menu.Items.Add(color);

        menu.Items.Add(Ui.Item(Box.RolledUp ? "Unroll" : "Roll up", ToggleRoll, Box.RolledUp ? G.Down : G.Up, "Double-click title"));
        menu.Items.Add(Tick("Lock in place", Box.Locked, () => { Box.Locked = !Box.Locked; _desk.Save(); ApplyLook(); }));
        var others = _desk.Boxes.Where(b => b != Box && b.Showing && (Box.Stack is null || b.Stack != Box.Stack)).ToList();
        if (others.Count > 0)
        {
            var stack = Ui.Item("Stack as a tab on", () => { }, null);
            foreach (var other in others) stack.Items.Add(Ui.Item(other.Title, () => _desk.StackWith(Box, other), null));
            menu.Items.Add(stack);
        }
        if (Box.Stack is not null) menu.Items.Add(Ui.Item("Take this tab out", () => _desk.Unstack(Box), null));
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("Remove the box…", RemoveBox, G.Delete));
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("Open TidyDeck", () => App.Current.ShowWindow(), G.Boxes));

        _menuOpen = true;
        menu.Closed += (_, _) =>
        {
            _menuOpen = false;
            if (_peeking && !IsMouseOver) _peekClose.Start();
        };
        if (under is not null)
        {
            menu.PlacementTarget = under;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        }
        menu.IsOpen = true;
    }

    private void RenameBox()
    {
        if (Dialog.Ask(null, "Rename the box", Box.Managed ? "Its folder gets the new name too." : "", Box.Title, "Rename") is not { } name) return;
        _desk.RenameBox(Box, name);
    }

    private void RemoveBox()
    {
        var text = Box.IsPortal
            ? "The folder and its files stay where they are; only the box goes."
            : "Its files and folders go back onto the desktop where the box was. Nothing is deleted.";
        if (!Dialog.Confirm(null, $"Remove \"{Box.Title}\"?", text, "Remove")) return;
        _desk.RemoveBox(Box);
    }

    private void ChangePortal()
    {
        var dialog = new OpenFolderDialog { Title = "The folder this box shows", InitialDirectory = Box.Portal };
        if (dialog.ShowDialog() != true) return;
        Box.Portal = dialog.FolderName;
        if (Box.Title == Path.GetFileName(_folder?.TrimEnd('\\') ?? "") || Box.Title.Length == 0) Box.Title = Path.GetFileName(dialog.FolderName.TrimEnd('\\'));
        _desk.Save();
        PortalChanged();
    }
}

using TidyDeck.Services;
using TidyDeck.Shell;

namespace TidyDeck.Boxes;

/// <summary>
/// Windows' own desktop icons in a box (Recycle Bin, This PC, â€¦): they aren't files, so they can't move; Windows' "Desktop icon settings"
/// hide them from the desktop while a box has them. The Recycle Bin's picture follows whether it's empty or full.
/// </summary>
internal sealed partial class Desk
{
    private bool? _binFull;
    private int _binTick;

    /// <summary>Puts Windows' icons in a box (out of any other box) and takes them off the desktop.</summary>
    public void Pin(Box box, IReadOnlyList<string> names)
    {
        if (!box.Managed) return;
        foreach (var name in names.Where(DesktopIcons.IsVirtual))
        {
            if (ShellItems.Parse(name) is var pidl && pidl == IntPtr.Zero) continue;   // not one Windows can show
            Native.ILFree(pidl);
            foreach (var other in Boxes.Where(b => b != box)) other.Pins.RemoveAll(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            if (!box.Pins.Contains(name, StringComparer.OrdinalIgnoreCase)) box.Pins.Add(name);
            if (!box.Items.Contains(name, StringComparer.OrdinalIgnoreCase)) box.Items.Add(name);
            DesktopIcons.Set(name, hidden: true);
        }
        Save();
        foreach (var w in _windows.Values) w.Reload();
        Refresh();
    }

    /// <summary>Back onto the desktop (Windows shows them again).</summary>
    public void Unpin(Box box, IReadOnlyList<string> names)
    {
        foreach (var name in names)
        {
            box.Pins.RemoveAll(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            box.Items.RemoveAll(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
            DesktopIcons.Set(name, hidden: false);
        }
        Save();
        WindowOf(box)?.Reload();
        Refresh();
    }

    /// <summary>Pinned icons stay off the desktop (someone may have turned one back on in Windows' settings meanwhile).</summary>
    private void HidePins()
    {
        foreach (var name in Boxes.SelectMany(b => b.Pins)) DesktopIcons.Set(name, hidden: true);
    }

    /// <summary>The Recycle Bin went from empty to full or back: its picture in a box changes too.</summary>
    private void CheckRecycleBin()
    {
        // asking Windows can take a moment (it looks at every drive): every other look (6 s) is soon enough
        if (_binTick++ % 2 != 0 || !Boxes.Any(b => b.Pins.Contains(DesktopIcons.RecycleBin, StringComparer.OrdinalIgnoreCase))) return;
        var full = DesktopIcons.RecycleBinFull();
        if (_binFull == full) return;
        var first = _binFull is null;
        _binFull = full;
        if (first) return;
        Icons.Forget(DesktopIcons.RecycleBin);
        foreach (var w in _windows.Values.Where(w => w.Box.Pins.Contains(DesktopIcons.RecycleBin, StringComparer.OrdinalIgnoreCase))) w.Rebuild();
    }
}

using System.Runtime.InteropServices;
using TidyDeck.Services;

namespace TidyDeck.Shell;

/// <summary>An icon on Windows' desktop: its parsing name (a full path, or ::{guid}) and where it sits, in screen pixels.</summary>
internal readonly record struct DeskIcon(string Name, int X, int Y);

/// <summary>
/// Explorer's desktop: the icons it shows and where (through its IFolderView, the same way Explorer's own windows are scripted), moving
/// them, and Windows' "Show desktop icons" switch. Reconnects by itself after Explorer restarts.
/// </summary>
internal sealed class DesktopView
{
    private IFolderView? _view;
    private IntPtr _listView, _defView;

    /// <summary>Windows' desktop window that holds the icons (Progman, or a WorkerW on some setups): boxes are owned by it.</summary>
    public IntPtr Host { get; private set; }

    public IntPtr ListView => _listView;

    public bool Connected => _view is not null && Native.IsWindow(_listView);

    /// <summary>Finds the desktop's windows and its folder view; false while Explorer isn't there (starting, restarting).</summary>
    public bool Connect()
    {
        Release();
        try
        {
            var progman = Native.FindWindowW("Progman", null);
            var defView = Native.FindWindowExW(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            var host = progman;
            if (defView == IntPtr.Zero)
            {
                // older layout: a WorkerW next to Progman holds the icons once a wallpaper app split them off
                var worker = IntPtr.Zero;
                while ((worker = Native.FindWindowExW(IntPtr.Zero, worker, "WorkerW", null)) != IntPtr.Zero)
                {
                    defView = Native.FindWindowExW(worker, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (defView != IntPtr.Zero) { host = worker; break; }
                }
            }
            if (defView == IntPtr.Zero) return false;
            var listView = Native.FindWindowExW(defView, IntPtr.Zero, "SysListView32", null);
            if (listView == IntPtr.Zero) return false;

            var windows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"))!)!;
            object loc = 0;   // CSIDL_DESKTOP
            object root = Type.Missing;
            var dispatch = windows.FindWindowSW(ref loc, ref root, 8 /* SWC_DESKTOP */, out _, 1 /* SWFO_NEEDDISPATCH */);
            var provider = (IComServiceProvider)dispatch;
            var service = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");   // SID_STopLevelBrowser
            var iid = typeof(IShellBrowser).GUID;
            if (provider.QueryService(ref service, ref iid, out var browser) != 0) return false;
            ((IShellBrowser)browser).QueryActiveShellView(out var view);
            _view = (IFolderView)view;
            _listView = listView;
            _defView = defView;
            Host = host;
            return true;
        }
        catch (Exception e)
        {
            Log.Write(e, "Desktop connect");
            Release();
            return false;
        }
    }

    public void Release()
    {
        if (_view is not null)
        {
            try { Marshal.ReleaseComObject(_view); } catch { }
        }
        _view = null;
        _listView = _defView = IntPtr.Zero;
        Host = IntPtr.Zero;
    }

    /// <summary>The listview's top-left corner on the screen (item positions are relative to it).</summary>
    private POINT Origin()
    {
        var p = new POINT(0, 0);
        Native.ClientToScreen(_listView, ref p);
        return p;
    }

    /// <summary>The desktop's own area on the screen (all screens together).</summary>
    public Services.Rect Area
    {
        get
        {
            Native.GetClientRect(_listView, out var r);
            var o = Origin();
            return new Services.Rect(o.X, o.Y, r.Right - r.Left, r.Bottom - r.Top);
        }
    }

    /// <summary>The room one icon takes (Explorer's grid spacing), in pixels.</summary>
    public (int W, int H) Spacing
    {
        get
        {
            if (_view is null || _view.GetSpacing(out var p) != 0 || p.X <= 0) return (76, 100);
            return (p.X, p.Y);
        }
    }

    /// <summary>Every icon on the desktop with its place; null when Explorer can't be reached (then call Connect again).</summary>
    public List<DeskIcon>? Read()
    {
        if (_view is null) return null;
        try
        {
            var o = Origin();
            if (_view.ItemCount(2 /* SVGIO_ALLVIEW */, out var count) != 0) return null;
            var list = new List<DeskIcon>(count);
            for (var i = 0; i < count; i++)
            {
                if (_view.Item(i, out var pidl) != 0 || pidl == IntPtr.Zero) continue;
                try
                {
                    if (Native.SHGetNameFromIDList(pidl, Native.SIGDN_DESKTOPABSOLUTEPARSING, out var name) != 0) continue;
                    // a desktop item's ID is relative to the desktop, which is the top of the shell's tree: it's also its absolute ID
                    if (!System.IO.Path.IsPathFullyQualified(name)) ShellItems.Remember(name, pidl);
                    _view.GetItemPosition(pidl, out var p);
                    list.Add(new DeskIcon(name, p.X + o.X, p.Y + o.Y));
                }
                finally { Native.CoTaskMemFree(pidl); }
            }
            return list;
        }
        catch (Exception e) when (e is COMException or InvalidComObjectException or InvalidCastException)
        {
            Release();
            return null;
        }
    }

    /// <summary>Moves icons (by parsing name) to screen positions; false when Explorer couldn't be reached.</summary>
    public bool Move(IReadOnlyDictionary<string, (int X, int Y)> spots)
    {
        if (_view is null || spots.Count == 0) return _view is not null;
        var pidls = new List<IntPtr>();
        var points = new List<POINT>();
        try
        {
            var o = Origin();
            if (_view.ItemCount(2, out var count) != 0) return false;
            for (var i = 0; i < count; i++)
            {
                if (_view.Item(i, out var pidl) != 0 || pidl == IntPtr.Zero) continue;
                if (Native.SHGetNameFromIDList(pidl, Native.SIGDN_DESKTOPABSOLUTEPARSING, out var name) == 0 && spots.TryGetValue(name, out var at))
                {
                    pidls.Add(pidl);
                    points.Add(new POINT(at.X - o.X, at.Y - o.Y));
                }
                else Native.CoTaskMemFree(pidl);
            }
            if (pidls.Count > 0)
                _view.SelectAndPositionItems((uint)pidls.Count, [.. pidls], [.. points], 0x80 /* SVSI_POSITIONITEM */);
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidComObjectException or InvalidCastException)
        {
            Release();
            return false;
        }
        finally
        {
            foreach (var p in pidls) Native.CoTaskMemFree(p);
        }
    }

    /// <summary>Windows' "Show desktop icons" (right-click the desktop › View).</summary>
    public bool IconsShowing => _listView != IntPtr.Zero && Native.IsWindowVisible(_listView);

    public void SetIconsShowing(bool show)
    {
        if (_defView == IntPtr.Zero || IconsShowing == show) return;
        Native.SendMessageW(_defView, 0x0111 /* WM_COMMAND */, new IntPtr(0x7402), IntPtr.Zero);
    }

    /// <summary>True when the window under a screen point is the desktop itself (its icons' view or the wallpaper).</summary>
    public bool IsDesktopWindow(IntPtr window)
    {
        if (window == IntPtr.Zero) return false;
        if (window == _listView || window == _defView || window == Host) return true;
        var cls = Native.ClassOf(window);
        if (cls is "Progman") return true;
        if (cls is "WorkerW") return Native.FindWindowExW(window, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero || Native.GetParent(window) == Host;
        if (cls is "SysListView32" or "SHELLDLL_DefView")
        {
            var top = Native.GetAncestor(window, 2 /* GA_ROOT */);
            return Native.ClassOf(top) is "Progman" or "WorkerW";
        }
        return false;
    }
}

using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using TidyDeck.Services;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace TidyDeck.Shell;

/// <summary>What a box shows about one item (a desktop icon or a file in a portal's folder).</summary>
internal sealed record ItemInfo(string Name, string Display, bool IsFolder, string? Path, string Ext, DateTime Modified, long Size, string TypeName)
{
    public bool IsVirtual => Path is null;
}

/// <summary>A file or folder TidyDeck moved (or copied): where it was and where it is now.</summary>
internal sealed record Moved(string From, string To);

/// <summary>A line of a right-click menu TidyDeck adds over Windows' own (its submenu, when Run is null).</summary>
internal sealed record MenuEntry(string Text, Action? Run, IReadOnlyList<MenuEntry>? Sub = null, bool Enabled = true);

/// <summary>Things done to shell items by their parsing names: names, opening, Windows' own right-click menu, drag data, renaming.</summary>
internal static class ShellItems
{
    /// <summary>
    /// The item IDs Explorer's desktop handed out, by parsing name: some desktop items can't be found again from their name (the
    /// Recycle Bin's "::{645FF040-…}" is refused by Windows), so the desktop's own IDs are used for them.
    /// </summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Keeps a copy of a desktop item's ID (from <see cref="DesktopView.Read"/>).</summary>
    public static void Remember(string name, IntPtr pidl)
    {
        var size = (int)Native.ILGetSize(pidl);
        if (size <= 0) return;
        if (Known.TryGetValue(name, out var old) && old.Length == size) return;
        var bytes = new byte[size];
        Marshal.Copy(pidl, bytes, 0, size);
        Known[name] = bytes;
    }

    /// <summary>An absolute item ID list for a parsing name (free it with ILFree), or zero.</summary>
    /// <summary>Windows' desktop icons by the known folder behind them (they parse even while hidden from the desktop).</summary>
    private static readonly Dictionary<string, Guid> KnownFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["::{645FF040-5081-101B-9F08-00AA002F954E}"] = new("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC"),   // Recycle Bin
        ["::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"] = new("0AC0837C-BBF8-452A-850D-79D08E667CA7"),   // This PC
        ["::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}"] = new("D20BEEC4-5CA8-4905-AE3B-BF251EA09B53"),   // Network
        ["::{5399E694-6CE5-4D6C-8FCE-1D8870FDCBA0}"] = new("82A74AEB-AEB4-465C-A014-D097EE346D63"),   // Control Panel
        ["::{59031A47-3F72-44A7-89C5-5595FE6B30EE}"] = new("F3CE0F7C-4901-4ACC-8648-D5D44B04EF8F"),   // the user's folder
    };

    public static IntPtr Parse(string name)
    {
        if (Native.SHParseDisplayName(name, IntPtr.Zero, out var pidl, 0, out _) == 0) return pidl;
        if (KnownFolders.TryGetValue(name, out var folder) && Native.SHGetKnownFolderIDList(ref folder, 0, IntPtr.Zero, out pidl) == 0) return pidl;
        if (!Known.TryGetValue(name, out var bytes)) return IntPtr.Zero;
        var copy = Marshal.AllocCoTaskMem(bytes.Length);
        Marshal.Copy(bytes, 0, copy, bytes.Length);
        return copy;
    }

    public static ItemInfo Info(string name)
    {
        string display = name;
        var pidl = Parse(name);
        if (pidl != IntPtr.Zero)
        {
            try
            {
                if (Native.SHGetNameFromIDList(pidl, Native.SIGDN_NORMALDISPLAY, out var d) == 0) display = d;
            }
            finally { Native.ILFree(pidl); }
        }
        try
        {
            if (Directory.Exists(name))
            {
                var d = new DirectoryInfo(name);
                return new ItemInfo(name, display, true, name, "", d.LastWriteTime, 0, "Folder");
            }
            if (File.Exists(name))
            {
                var f = new FileInfo(name);
                var ext = f.Extension.ToLowerInvariant();
                return new ItemInfo(name, display, false, name, ext, f.LastWriteTime, f.Length, ext.Length > 1 ? ext[1..] : "file");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        // This PC, Recycle Bin, Control Panel, …
        return new ItemInfo(name, display, false, null, "", DateTime.MinValue, 0, "system");
    }

    /// <summary>Opens items the way double-clicking them in Explorer does.</summary>
    public static void Open(IEnumerable<string> names, IntPtr owner)
    {
        foreach (var name in names)
        {
            var pidl = Parse(name);
            if (pidl == IntPtr.Zero) continue;
            try
            {
                var info = new Native.SHELLEXECUTEINFO
                {
                    cbSize = Marshal.SizeOf<Native.SHELLEXECUTEINFO>(),
                    fMask = Native.SEE_MASK_INVOKEIDLIST | Native.SEE_MASK_ASYNCOK,
                    hwnd = owner,
                    lpIDList = pidl,
                    nShow = 1,
                    lpDirectory = File.Exists(name) ? System.IO.Path.GetDirectoryName(name) : null
                };
                Native.ShellExecuteExW(ref info);
            }
            catch (Exception e) { Log.Write(e, "Open " + name); }
            finally { Native.ILFree(pidl); }
        }
    }

    /// <summary>Opens an Explorer window showing the items selected in their folder.</summary>
    public static void ShowInFolder(string path)
    {
        try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\""); }
        catch (Exception e) { Log.Write(e, "Show in folder"); }
    }

    // ---------- Windows' right-click menu ----------

    private static IContextMenu2? _menu2;
    private static IContextMenu3? _menu3;

    /// <summary>
    /// While Windows' menu is open, the owner window passes its menu messages here (for "Send to", "Open with", owner-drawn items);
    /// true when handled.
    /// </summary>
    public static bool MenuMessage(int msg, IntPtr w, IntPtr l, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (msg is not (0x0117 or 0x002B or 0x002C or 0x0120)) return false;   // WM_INITMENUPOPUP, DRAWITEM, MEASUREITEM, MENUCHAR
        try
        {
            if (_menu3 is not null) return _menu3.HandleMenuMsg2((uint)msg, w, l, out result) == 0;
            if (_menu2 is not null && msg != 0x0120) return _menu2.HandleMenuMsg((uint)msg, w, l) == 0;
        }
        catch { }
        return false;
    }

    private static object? Bind(IReadOnlyList<string> names, Guid handler, Guid iid)
    {
        var pidls = names.Select(Parse).Where(p => p != IntPtr.Zero).ToArray();
        if (pidls.Length == 0) return null;
        try
        {
            if (Native.SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out var array) != 0) return null;
            try
            {
                if (array.BindToHandler(IntPtr.Zero, handler, iid, out var ptr) != 0 || ptr == IntPtr.Zero) return null;
                try { return Marshal.GetObjectForIUnknown(ptr); }
                finally { Marshal.Release(ptr); }
            }
            finally { Marshal.ReleaseComObject(array); }
        }
        finally
        {
            foreach (var p in pidls) Native.ILFree(p);
        }
    }

    /// <summary>
    /// Shows Windows' own right-click menu for items (all from one folder), with TidyDeck's lines on top. <paramref name="verb"/> gets a
    /// picked command's verb first ("rename", "delete", …) and returns true when TidyDeck does it itself.
    /// </summary>
    public static void ContextMenu(IntPtr owner, IReadOnlyList<string> names, POINT at, IReadOnlyList<MenuEntry> ours, Func<string, bool>? verb = null)
    {
        if (Bind(names, Native.BHID_SFUIObject, Native.IID_IContextMenu) is not IContextMenu menu) return;
        var popup = Native.CreatePopupMenu();
        var actions = new Dictionary<int, Action>();
        var subMenus = new List<IntPtr>();
        try
        {
            var shift = (Native.GetKeyState(0x10) & 0x8000) != 0;
            // CMF_NORMAL | CMF_CANRENAME (| CMF_EXTENDEDVERBS with Shift, like Explorer)
            menu.QueryContextMenu(popup, 0, 1, 0x7FFF, 0x10u | (shift ? 0x100u : 0u));
            var id = 0x8000;
            void Add(IntPtr into, uint position, IReadOnlyList<MenuEntry> entries)
            {
                foreach (var e in entries)
                {
                    if (e.Sub is { Count: > 0 })
                    {
                        var sub = Native.CreatePopupMenu();
                        subMenus.Add(sub);
                        Add(sub, uint.MaxValue, e.Sub);
                        Native.InsertMenuW(into, position, Native.MF_BYPOSITION | Native.MF_POPUP | (e.Enabled ? 0 : Native.MF_GRAYED), (UIntPtr)(ulong)sub, e.Text);
                    }
                    else if (e.Text == "-") Native.InsertMenuW(into, position, Native.MF_BYPOSITION | Native.MF_SEPARATOR, UIntPtr.Zero, null);
                    else
                    {
                        actions[id] = e.Run ?? (() => { });
                        Native.InsertMenuW(into, position, Native.MF_BYPOSITION | Native.MF_STRING | (e.Enabled ? 0 : Native.MF_GRAYED), (UIntPtr)(uint)id++, e.Text);
                    }
                    if (position != uint.MaxValue) position++;
                }
            }
            if (ours.Count > 0)
            {
                Add(popup, 0, [.. ours, new MenuEntry("-", null)]);
            }
            _menu2 = menu as IContextMenu2;
            _menu3 = menu as IContextMenu3;
            Native.SetForegroundWindow(owner);
            var picked = Native.TrackPopupMenuEx(popup, Native.TPM_RETURNCMD | Native.TPM_RIGHTBUTTON, at.X, at.Y, owner, IntPtr.Zero);
            _menu2 = null;
            _menu3 = null;
            if (picked <= 0) return;
            if (actions.TryGetValue(picked, out var run)) { run(); return; }

            var name = new StringBuilder(256);
            var command = picked - 1;
            if (menu.GetCommandString((UIntPtr)(uint)command, 4 /* GCS_VERBW */, IntPtr.Zero, name, 256) == 0 && verb?.Invoke(name.ToString()) == true) return;
            Invoke(menu, owner, (IntPtr)command, at);
        }
        catch (Exception e) { Log.Write(e, "Context menu"); }
        finally
        {
            _menu2 = null;
            _menu3 = null;
            Native.DestroyMenu(popup);   // also destroys the submenus inserted into it
            Marshal.ReleaseComObject(menu);
        }
    }

    private static void Invoke(IContextMenu menu, IntPtr owner, IntPtr verb, POINT at, IntPtr verbW = default)
    {
        var mask = 0x4000u | 0x20000000u;   // CMIC_MASK_UNICODE | CMIC_MASK_PTINVOKE
        if ((Native.GetKeyState(0x10) & 0x8000) != 0) mask |= 0x10000000;   // shift down
        if ((Native.GetKeyState(0x11) & 0x8000) != 0) mask |= 0x40000000;   // control down
        var info = new CMINVOKECOMMANDINFOEX
        {
            cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFOEX>(),
            fMask = mask,
            hwnd = owner,
            lpVerb = verb,
            lpVerbW = verbW == default ? verb : verbW,
            nShow = 1,
            ptInvoke = at
        };
        var hr = menu.InvokeCommand(ref info);
        if (hr != 0 && hr != unchecked((int)0x800704C7)) Log.Write($"InvokeCommand {verb}: 0x{hr:X8}");   // 0x800704C7 = cancelled
    }

    /// <summary>Runs one of Windows' commands on items by its verb ("delete", "copy", "cut", "properties", "paste" on a folder).</summary>
    public static void Verb(IntPtr owner, IReadOnlyList<string> names, string verb)
    {
        if (Bind(names, Native.BHID_SFUIObject, Native.IID_IContextMenu) is not IContextMenu menu) return;
        var popup = Native.CreatePopupMenu();
        var ansi = Marshal.StringToHGlobalAnsi(verb);
        var wide = Marshal.StringToHGlobalUni(verb);
        try
        {
            menu.QueryContextMenu(popup, 0, 1, 0x7FFF, 0);
            Native.GetCursorPos(out var at);
            Invoke(menu, owner, ansi, at, wide);
        }
        catch (Exception e) { Log.Write(e, "Verb " + verb); }
        finally
        {
            Marshal.FreeHGlobal(ansi);
            Marshal.FreeHGlobal(wide);
            Native.DestroyMenu(popup);
            Marshal.ReleaseComObject(menu);
        }
    }

    // ---------- dragging ----------

    /// <summary>Windows' own data object for items (what Explorer hands out when you drag them).</summary>
    public static ComDataObject? DataObject(IReadOnlyList<string> names) =>
        Bind(names, Native.BHID_DataObject, Native.IID_IDataObject) as ComDataObject;

    // ---------- renaming ----------

    /// <summary>The name to edit (without the extension when Explorer hides it), or null when it can't be renamed.</summary>
    public static string? EditingName(string name)
    {
        if (!File.Exists(name) && !Directory.Exists(name)) return null;
        var pidl = Parse(name);
        if (pidl == IntPtr.Zero) return System.IO.Path.GetFileName(name);
        try
        {
            return Native.SHGetNameFromIDList(pidl, Native.SIGDN_PARENTRELATIVEEDITING, out var editing) == 0 ? editing : System.IO.Path.GetFileName(name);
        }
        finally { Native.ILFree(pidl); }
    }

    /// <summary>Renames a file or folder; returns its new full path. Throws with a message for the user when it can't.</summary>
    public static string Rename(string path, string typed)
    {
        typed = typed.Trim();
        if (typed.Length == 0) throw new InvalidOperationException("A name can't be empty.");
        if (typed.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidOperationException("A name can't contain any of these: \\ / : * ? \" < > |");
        var folder = System.IO.Path.GetDirectoryName(path)!;
        var isDir = Directory.Exists(path);
        var newName = typed;
        if (!isDir)
        {
            // Explorer hid the extension while editing: keep it
            var editing = EditingName(path);
            var ext = System.IO.Path.GetExtension(path);
            if (editing is not null && ext.Length > 0 && !editing.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) newName = typed + ext;
        }
        var target = System.IO.Path.Combine(folder, newName);
        if (string.Equals(target, path, StringComparison.Ordinal)) return path;
        if (!string.Equals(target, path, StringComparison.OrdinalIgnoreCase) && (File.Exists(target) || Directory.Exists(target)))
            throw new InvalidOperationException($"There's already something called \"{newName}\" there.");
        if (isDir) Directory.Move(path, target);
        else File.Move(path, target);
        return target;
    }

    /// <summary>True when Explorer shows hidden files (its "Hidden items" switch).</summary>
    public static bool ShowHidden()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            return key?.GetValue("Hidden") is int v && v == 1;
        }
        catch { return false; }
    }

    // ---------- copying and moving ----------

    /// <summary>
    /// Copies or moves files and folders into a folder with Windows' own progress and "replace or skip" dialogs (run it off the UI
    /// thread); returns where each one ended up (those that made it).
    /// </summary>
    public static List<Moved> Transfer(IReadOnlyList<string> sources, string folder, bool move)
    {
        var done = new List<Moved>();
        foreach (var source in sources)
        {
            var name = System.IO.Path.GetFileName(source.TrimEnd('\\'));
            if (Paths.Same(System.IO.Path.GetDirectoryName(source.TrimEnd('\\')) ?? "", folder)) continue;
            // a name that's taken gets " (2)": nothing is ever replaced
            var target = Paths.Free(folder, name);
            try
            {
                if (Directory.Exists(source))
                {
                    if (move) Microsoft.VisualBasic.FileIO.FileSystem.MoveDirectory(source, target, Microsoft.VisualBasic.FileIO.UIOption.AllDialogs);
                    else Microsoft.VisualBasic.FileIO.FileSystem.CopyDirectory(source, target, Microsoft.VisualBasic.FileIO.UIOption.AllDialogs);
                }
                else if (File.Exists(source))
                {
                    if (move) Microsoft.VisualBasic.FileIO.FileSystem.MoveFile(source, target, Microsoft.VisualBasic.FileIO.UIOption.AllDialogs);
                    else Microsoft.VisualBasic.FileIO.FileSystem.CopyFile(source, target, Microsoft.VisualBasic.FileIO.UIOption.AllDialogs);
                }
                else continue;
                if (File.Exists(target) || Directory.Exists(target)) done.Add(new Moved(source, target));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception e) { Log.Write(e, "Transfer " + source); }
        }
        return done;
    }

    /// <summary>Same drive (a move), else a copy, like Explorer; Ctrl copies, Shift moves.</summary>
    public static bool MoveByDefault(IReadOnlyList<string> sources, string folder, bool ctrl, bool shift)
    {
        if (ctrl) return false;
        if (shift) return true;
        var root = System.IO.Path.GetPathRoot(folder) ?? "";
        return sources.All(s => string.Equals(System.IO.Path.GetPathRoot(s), root, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Sends files and folders to the Recycle Bin (quietly; errors are logged and the rest go on). Returns how many went.</summary>
    public static int Bin(IEnumerable<string> paths)
    {
        var n = 0;
        foreach (var p in paths)
        {
            try
            {
                if (Directory.Exists(p))
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                else if (File.Exists(p))
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                else continue;
                n++;
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Log.Write(e, "Bin " + p); }
        }
        return n;
    }
}

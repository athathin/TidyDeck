using System.Runtime.InteropServices;
using Microsoft.Win32;
using TidyDeck.Services;

namespace TidyDeck.Shell;

/// <summary>
/// Windows' own desktop icons (Recycle Bin, This PC, Network, …): shown or hidden with Windows' "Desktop icon settings" (the same
/// registry values), which works whatever File Explorer's hidden-files setting is. Also: is the Recycle Bin empty?
/// </summary>
internal static class DesktopIcons
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\HideDesktopIcons\NewStartPanel";
    public const string RecycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";

    /// <summary>"::{guid}" (one of Windows' own icons, not a file).</summary>
    public static bool IsVirtual(string name) => name.StartsWith("::{", StringComparison.Ordinal);

    private static string? Guid(string name)
    {
        if (!IsVirtual(name)) return null;
        var end = name.IndexOf('}');
        return end > 2 ? name[2..(end + 1)] : null;
    }

    /// <summary>Hides or shows one of Windows' desktop icons, and tells Explorer.</summary>
    public static void Set(string name, bool hidden)
    {
        if (Guid(name) is not { } guid) return;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Key);
            if (hidden) key.SetValue(guid, 1, RegistryValueKind.DWord);
            else key.DeleteValue(guid, false);
            Native.SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            Log.Write(e, "Desktop icon " + name);
        }
    }

    /// <summary>True when the Recycle Bin has something in it (on any drive).</summary>
    public static bool RecycleBinFull()
    {
        var info = new Native.SHQUERYRBINFO { cbSize = Marshal.SizeOf<Native.SHQUERYRBINFO>() };
        return Native.SHQueryRecycleBinW(null, ref info) == 0 && info.i64NumItems > 0;
    }
}

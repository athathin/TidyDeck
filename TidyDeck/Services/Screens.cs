using TidyDeck.Shell;

namespace TidyDeck.Services;

/// <summary>One screen: its whole area and the part not under the taskbar, in pixels.</summary>
internal sealed record ScreenInfo(Rect Bounds, Rect Work, bool Primary, double Scale);

internal static class Screens
{
    public static List<ScreenInfo> All()
    {
        var list = new List<ScreenInfo>();
        Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var info = new Native.MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITORINFOEX>() };
            if (Native.GetMonitorInfoW(monitor, ref info))
            {
                double scale = 1;
                try
                {
                    if (Native.GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0) scale = dpi / 96.0;
                }
                catch { }
                list.Add(new ScreenInfo(ToRect(info.rcMonitor), ToRect(info.rcWork), (info.dwFlags & 1) != 0, scale));
            }
            return true;
        }, IntPtr.Zero);
        // the main screen first, then left to right
        return [.. list.OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y)];
    }

    private static Rect ToRect(RECT r) => new(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);

    public static List<Rect> WorkAreas() => [.. All().Select(s => s.Work)];

    /// <summary>The screen setup as text ("1920x1080@0,0;2560x1440@1920,0"): an arrangement is remembered per setup.</summary>
    public static string Signature(IEnumerable<ScreenInfo> screens) =>
        string.Join(";", screens.Select(s => s.Bounds).OrderBy(b => b.X).ThenBy(b => b.Y).Select(b => $"{b.W}x{b.H}@{b.X},{b.Y}"));

    public static string Signature() => Signature(All());

    /// <summary>The screen setup in words ("1 screen, 1920×1080").</summary>
    public static string Describe(string signature)
    {
        var parts = signature.Split(';', StringSplitOptions.RemoveEmptyEntries);
        var sizes = parts.Select(p => p.Split('@')[0].Replace('x', '×'));
        return parts.Length == 1 ? "1 screen, " + sizes.First() : $"{parts.Length} screens: " + string.Join(", ", sizes);
    }

    /// <summary>The screen a point is on (the main one if none).</summary>
    public static ScreenInfo At(int x, int y)
    {
        var all = All();
        return all.FirstOrDefault(s => s.Bounds.Contains(x, y)) ?? all.FirstOrDefault() ?? new ScreenInfo(new Rect(0, 0, 1920, 1080), new Rect(0, 0, 1920, 1040), true, 1);
    }
}

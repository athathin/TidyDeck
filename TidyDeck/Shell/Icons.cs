using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TidyDeck.Services;

namespace TidyDeck.Shell;

/// <summary>
/// Items' pictures (their icon, or a thumbnail for pictures and videos, like Explorer) at a pixel size, made on a background thread of
/// their own (shell extensions want one that's STA) and kept while they don't change.
/// </summary>
internal static class Icons
{
    private sealed record Job(string Name, int Pixels, Action<ImageSource?> Done, Dispatcher Back);

    private static readonly BlockingCollection<Job> Jobs = [];
    private static readonly ConcurrentDictionary<(string, int), (DateTime Stamp, ImageSource? Image)> Cache = new(StringTupleComparer.Instance);
    private static Thread? _worker;

    /// <summary>The picture now if known (else null), and <paramref name="done"/> later on the caller's thread once it's made.</summary>
    public static ImageSource? Get(string name, int pixels, Action<ImageSource?> done)
    {
        if (Cache.TryGetValue((name, pixels), out var hit) && hit.Stamp == Stamp(name)) return hit.Image;
        // portals can look through many folders: past ~1500 pictures (a few MB) start again rather than keep them all
        if (Cache.Count > 1500) Cache.Clear();
        Start();
        Jobs.Add(new Job(name, pixels, done, Dispatcher.CurrentDispatcher));
        return hit.Image;   // the old picture (if any) until the new one is made
    }

    /// <summary>Forgets an item's pictures (it changed, or it's gone).</summary>
    public static void Forget(string name)
    {
        foreach (var key in Cache.Keys.Where(k => string.Equals(k.Item1, name, StringComparison.OrdinalIgnoreCase)).ToList()) Cache.TryRemove(key, out _);
    }

    private static DateTime Stamp(string name)
    {
        try
        {
            // a folder's icon doesn't change with its contents, so folders (and This PC, Recycle Bin, …) keep theirs
            if (File.Exists(name)) return File.GetLastWriteTimeUtc(name);
        }
        catch { }
        return DateTime.MinValue;
    }

    private static void Start()
    {
        if (_worker is not null) return;
        _worker = new Thread(Work) { IsBackground = true, Name = "TidyDeck icons", Priority = ThreadPriority.BelowNormal };
        _worker.SetApartmentState(ApartmentState.STA);
        _worker.Start();
    }

    private static void Work()
    {
        foreach (var job in Jobs.GetConsumingEnumerable())
        {
            ImageSource? image = null;
            var stamp = Stamp(job.Name);
            if (Cache.TryGetValue((job.Name, job.Pixels), out var hit) && hit.Stamp == stamp) image = hit.Image;
            else
            {
                try { image = Make(job.Name, job.Pixels); }
                catch (Exception e) { Log.Write(e, "Icon " + job.Name); }
                Cache[(job.Name, job.Pixels)] = (stamp, image);
            }
            job.Back.BeginInvoke(() => job.Done(image), DispatcherPriority.Background);
        }
    }

    private static ImageSource? Make(string name, int pixels)
    {
        var pidl = ShellItems.Parse(name);
        if (pidl == IntPtr.Zero) return null;
        try
        {
            if (Native.SHCreateItemFromIDList(pidl, Native.IID_IShellItem, out var item) != 0) return null;
            try
            {
                var factory = (IShellItemImageFactory)item;
                // SIIGBF_BIGGERSIZEOK: the shell may hand a bigger picture (scaled down here); thumbnails allowed
                if (factory.GetImage(new SIZE { cx = pixels, cy = pixels }, 0x1, out var bitmap) != 0 || bitmap == IntPtr.Zero) return null;
                try { return FromHBitmap(bitmap); }
                finally { Native.DeleteObject(bitmap); }
            }
            finally { Marshal.ReleaseComObject(item); }
        }
        finally { Native.ILFree(pidl); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DIBSECTION
    {
        public Native.BITMAP dsBm;
        public Native.BITMAPINFOHEADER dsBmih;
        public uint b0, b1, b2;
        public IntPtr dshSection;
        public uint dsOffset;
    }

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetDib(IntPtr obj, int size, out DIBSECTION dib);

    /// <summary>A shell bitmap (32-bit, alpha premultiplied, often bottom-up) as a frozen WPF picture that keeps its see-through parts.</summary>
    private static BitmapSource? FromHBitmap(IntPtr bitmap)
    {
        if (GetDib(bitmap, Marshal.SizeOf<DIBSECTION>(), out var dib) == 0 || dib.dsBm.bmBits == IntPtr.Zero || dib.dsBm.bmBitsPixel != 32)
        {
            var plain = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, System.Windows.Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            plain.Freeze();
            return plain;
        }
        var w = dib.dsBm.bmWidth;
        var h = dib.dsBm.bmHeight;
        var stride = dib.dsBm.bmWidthBytes;
        var pixels = new byte[stride * h];
        Marshal.Copy(dib.dsBm.bmBits, pixels, 0, pixels.Length);
        if (dib.dsBmih.biHeight > 0)
        {
            // bottom-up: flip
            var row = new byte[stride];
            for (var y = 0; y < h / 2; y++)
            {
                Buffer.BlockCopy(pixels, y * stride, row, 0, stride);
                Buffer.BlockCopy(pixels, (h - 1 - y) * stride, pixels, y * stride, stride);
                Buffer.BlockCopy(row, 0, pixels, (h - 1 - y) * stride, stride);
            }
        }
        var anyAlpha = false;
        for (var i = 3; i < pixels.Length; i += 4)
            if (pixels[i] != 0) { anyAlpha = true; break; }
        var source = BitmapSource.Create(w, h, 96, 96, anyAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, pixels, stride);
        source.Freeze();
        return source;
    }

    /// <summary>A picture as a 32-bit top-down bitmap (premultiplied alpha) for Windows' drag image; the caller hands it over or deletes it.</summary>
    public static IntPtr ToHBitmap(BitmapSource source, out int width, out int height)
    {
        var converted = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        width = converted.PixelWidth;
        height = converted.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);
        var header = new Native.BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<Native.BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height,
            biPlanes = 1,
            biBitCount = 32
        };
        var bitmap = Native.CreateDIBSection(IntPtr.Zero, ref header, 0, out var bits, IntPtr.Zero, 0);
        if (bitmap != IntPtr.Zero) Marshal.Copy(pixels, 0, bits, pixels.Length);
        return bitmap;
    }

    private sealed class StringTupleComparer : IEqualityComparer<(string, int)>
    {
        public static readonly StringTupleComparer Instance = new();
        public bool Equals((string, int) a, (string, int) b) => a.Item2 == b.Item2 && string.Equals(a.Item1, b.Item1, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string, int) k) => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(k.Item1), k.Item2);
    }
}

using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.Shell;

public sealed class WindowsShellIconService : IShellIconService, IDisposable
{
    private static readonly Guid ImageFactoryInterface = new("BCC18B79-BA16-442F-80C4-8A59C30C463B");
    private static readonly Guid ImageListInterface = new("46EB5926-582E-4017-9FDF-E8998DAA0950");
    private const int MaxEntries = 192;
    private const long MaxBytes = 24 * 1024 * 1024;
    private static readonly TimeSpan MaximumAge = TimeSpan.FromMinutes(4);
    private readonly ShellApartment[] apartments = [new("Dock Shell Icon 1"), new("Dock Shell Icon 2")];
    private readonly object cacheGate = new();
    private readonly Dictionary<CacheKey, LinkedListNode<CacheEntry>> cache = new();
    private readonly LinkedList<CacheEntry> recent = new();
    private long cacheBytes;
    private int nextApartment;

    public async Task<ShellIconResult> GetIconAsync(ShellIconRequest request, CancellationToken cancellationToken = default)
    {
        var actualPixels = Math.Clamp(request.PixelSize, 12, 256);
        var key = new CacheKey(request.Source.StableId, request.Source.FileSystemPath, request.Source.KnownLocation,
            actualPixels, request.Override);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Source.AbsolutePidl.IsEmpty && TryGetCached(key) is { } cached)
                return new(request.Generation, request.Source.StableId, ShellIconStatus.Loaded, cached);

            var index = (int)((uint)Interlocked.Increment(ref nextApartment) % (uint)apartments.Length);
            var priority = request.IsPrefetch ? DispatcherPriority.Background : DispatcherPriority.Normal;
            var pending = apartments[index].RunAsync(() => Extract(request, actualPixels, cancellationToken), cancellationToken, priority);
            var image = await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (image is null)
                return new(request.Generation, request.Source.StableId, ShellIconStatus.Unavailable);

            if (request.Source.AbsolutePidl.IsEmpty)
                Cache(key, image);
            return new(request.Generation, request.Source.StableId, ShellIconStatus.Loaded, image);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(request.Generation, request.Source.StableId, ShellIconStatus.Canceled);
        }
        catch (Exception exception) when (IsImageError(exception))
        {
            var native = ShellErrors.Win32Code(exception.HResult);
            return new(request.Generation, request.Source.StableId, ShellErrors.IsMissing(native)
                ? ShellIconStatus.Missing : ShellIconStatus.Failed);
        }
    }

    private static BitmapSource? Extract(ShellIconRequest request, int pixels, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Override is { } icon)
        {
            try
            {
                if (ExtractOverride(icon, pixels) is { } custom)
                    return custom;
            }
            catch (Exception exception) when (IsImageError(exception))
            {
                // A missing or unreadable custom icon can use the regular system icon.
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var parsingName = ShellIdentity.ParsingName(request.Source);
        nint pidl = 0;
        nint bitmap = 0;
        object? item = null;
        try
        {
            if (request.Source.FileSystemPath is { } sourcePath)
            {
                var attributes = File.GetAttributes(sourcePath);
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
                    if (extension == ".exe" && ExtractResourceIcon(sourcePath, 0, pixels) is { } executableIcon)
                        return executableIcon;
                    if (extension is ".lnk" or ".url" && ExtractShortcutIcon(sourcePath, pixels) is { } shortcutIcon)
                        return shortcutIcon;
                }
            }
            if (!request.Source.AbsolutePidl.IsEmpty)
            {
                pidl = ShellNative.CopyPidl(request.Source.AbsolutePidl);
                Marshal.ThrowExceptionForHR(ShellNative.SHCreateItemFromIDList(pidl, ImageFactoryInterface, out item));
            }
            else if (parsingName is not null)
            {
                Marshal.ThrowExceptionForHR(ShellNative.SHCreateItemFromParsingName(parsingName, 0, ImageFactoryInterface, out item));
            }

            if (item is not IShellItemImageFactory factory)
                return null;

            const uint iconOnly = 0x00000004;
            Marshal.ThrowExceptionForHR(factory.GetImage(new(pixels, pixels), iconOnly, out bitmap));
            return bitmap == 0 ? null : Freeze(Imaging.CreateBitmapSourceFromHBitmap(
                bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()));
        }
        finally
        {
            if (bitmap != 0)
                _ = DeleteObject(bitmap);
            if (item is not null)
                Marshal.ReleaseComObject(item);
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    private static BitmapSource? ExtractShortcutIcon(string path, int pixels)
    {
        const uint systemIconIndex = 0x00004000;
        if (SHGetFileInfoW(path, 0, out var file, (uint)Marshal.SizeOf<ShellFileInfo>(), systemIconIndex) == 0)
            return null;

        int size = pixels switch { <= 16 => 1, <= 32 => 0, <= 48 => 2, _ => 4 };
        if (SHGetImageList(size, ImageListInterface, out nint imageList) < 0 || imageList == 0)
            return null;

        // The Shell supplies the shortcut's own base icon index, including a custom icon location.
        // Fetching that index with only ILD_TRANSPARENT leaves the arrow overlay out.
        nint icon = 0;
        try
        {
            const uint transparent = 1;
            icon = ImageList_GetIcon(imageList, file.IconIndex, transparent);
            return icon == 0 ? null : Freeze(Imaging.CreateBitmapSourceFromHIcon(
                icon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(pixels, pixels)));
        }
        finally
        {
            if (icon != 0)
                _ = DestroyIcon(icon);
            _ = Marshal.Release(imageList);
        }
    }

    private static BitmapSource? ExtractOverride(DockIcon icon, int pixels)
    {
        var path = Environment.ExpandEnvironmentVariables(icon.Path);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (icon.ResourceIndex is not null || extension is ".ico" or ".exe" or ".dll" or ".icl" or ".cpl")
            return ExtractResourceIcon(path, icon.ResourceIndex ?? 0, pixels);

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (frame.PixelWidth >= frame.PixelHeight)
            image.DecodePixelWidth = pixels;
        else
            image.DecodePixelHeight = pixels;
        image.EndInit();
        return Freeze(image);
    }

    private static BitmapSource? ExtractResourceIcon(string path, int index, int pixels)
    {
        nint icon = 0;
        try
        {
            int result = SHDefExtractIconW(path, index, 0, out icon, 0, (uint)pixels);
            return result < 0 || icon == 0 ? null : Freeze(Imaging.CreateBitmapSourceFromHIcon(
                icon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(pixels, pixels)));
        }
        finally
        {
            if (icon != 0)
                _ = DestroyIcon(icon);
        }
    }

    private static BitmapSource Freeze(BitmapSource image)
    {
        image.Freeze();
        return image;
    }

    private static bool IsImageError(Exception exception) =>
        exception is COMException or IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or FormatException;

    private BitmapSource? TryGetCached(CacheKey key)
    {
        lock (cacheGate)
        {
            if (!cache.TryGetValue(key, out var node))
                return null;
            if (DateTimeOffset.UtcNow - node.Value.Created >= MaximumAge)
            {
                Remove(node);
                return null;
            }

            recent.Remove(node);
            recent.AddFirst(node);
            return node.Value.Image;
        }
    }

    private void Cache(CacheKey key, BitmapSource image)
    {
        var size = (long)image.PixelWidth * image.PixelHeight * 4;
        if (size > MaxBytes)
            return;

        lock (cacheGate)
        {
            if (cache.TryGetValue(key, out var old))
                Remove(old);
            var node = recent.AddFirst(new CacheEntry(key, image, size, DateTimeOffset.UtcNow));
            cache.Add(key, node);
            cacheBytes += size;
            while (cache.Count > MaxEntries || cacheBytes > MaxBytes)
                Remove(recent.Last!);
        }
    }

    private void Remove(LinkedListNode<CacheEntry> node)
    {
        recent.Remove(node);
        cache.Remove(node.Value.Key);
        cacheBytes -= node.Value.Bytes;
    }

    public void Dispose()
    {
        foreach (var apartment in apartments)
            apartment.Dispose();
    }

    private sealed record CacheKey(string StableId, string? Path, DockKnownLocation? Location, int Pixels, DockIcon? Override);
    private sealed record CacheEntry(CacheKey Key, BitmapSource Image, long Bytes, DateTimeOffset Created);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PixelSize(int Width, int Height);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        public nint Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(PixelSize size, uint flags, out nint bitmap);
    }

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHDefExtractIconW(string path, int index, uint flags, out nint large, nint small, uint iconSize);

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfoW(string path, uint attributes, out ShellFileInfo info, uint size, uint flags);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetImageList(int list, in Guid iid, out nint imageList);

    [DllImport("comctl32.dll", ExactSpelling = true)]
    private static extern nint ImageList_GetIcon(nint imageList, int index, uint style);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint graphicsObject);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);
}

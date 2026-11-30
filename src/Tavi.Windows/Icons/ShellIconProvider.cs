using System.Collections.Concurrent;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using Tavi.Application.Ports;
using Tavi.Windows.Launching;
using Tavi.Windows.Native;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Tavi.Windows.Icons;

[ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItemImageFactory
{
    [PreserveSig] int GetImage(SizeNative size, uint flags, out nint bitmap);
}

[StructLayout(LayoutKind.Sequential)]
internal struct BitmapInfoHeader
{
    public int Size, Width, Height;
    public ushort Planes, BitCount;
    public uint Compression, SizeImage;
    public int XPelsPerMeter, YPelsPerMeter;
    public uint ColorsUsed, ColorsImportant;
}

/// <summary>
/// Shell icons for pins (docs/01, docs/04). Asking the shell for an icon may touch the file or its share, so every load
/// runs on its own STA thread with a bounded degree of parallelism. A caller that waits longer than the timeout gets null
/// and keeps the generic icon for now. A finished load, including a genuine failure, is cached per path and size, so an
/// offline share is asked once per session rather than on every render. Pixels are premultiplied BGRA, top-down.
/// </summary>
public sealed class ShellIconProvider : IIconProvider
{
    private static readonly Guid ShellItemImageFactoryIid = typeof(IShellItemImageFactory).GUID;
    private const uint SiigbfIconOnly = 0x4, SiigbfBiggerSizeOk = 0x1;
    private const uint CoinitApartmentThreaded = 2;
    private const int MaxCacheEntries = 512;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    private readonly ConcurrentDictionary<(string Path, int Size), Task<IconImage?>> _cache = new();
    private readonly SemaphoreSlim _parallel = new(4, 4);
    private static readonly HttpClient FaviconHttp = CreateFaviconClient();

    private static HttpClient CreateFaviconClient()
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Tavi/1.0");
        return client;
    }

    public Task<IconImage?> GetIconAsync(string path, int sizePx, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path)) return Task.FromResult<IconImage?>(null);
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim());
        if (!Path.IsPathFullyQualified(expanded)) return Task.FromResult<IconImage?>(null);
        return Cached((expanded.ToUpperInvariant(), sizePx), () => Extract(expanded, sizePx), cancellationToken);
    }

    public Task<IconImage?> GetWindowIconAsync(nint hwnd, string? imagePath, int sizePx, CancellationToken cancellationToken)
    {
        var key = "hwnd:" + hwnd.ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + (imagePath ?? "");
        return Cached((key, sizePx), () => ExtractWindow(hwnd, imagePath, sizePx), cancellationToken);
    }

    public Task<IconImage?> GetIconAtIndexAsync(string path, int index, int sizePx, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || index < 0) return Task.FromResult<IconImage?>(null);
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim());
        if (!Path.IsPathFullyQualified(expanded)) return Task.FromResult<IconImage?>(null);
        var key = $"idx:{expanded.ToUpperInvariant()}#{index}";
        return Cached((key, sizePx), () => ExtractAtIndex(expanded, index, sizePx), cancellationToken);
    }

    public Task<IReadOnlyList<IconImage>> ListFileIconsAsync(string path, int sizePx, int maxCount, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || maxCount <= 0) return Task.FromResult<IReadOnlyList<IconImage>>([]);
        var expanded = Environment.ExpandEnvironmentVariables(path.Trim());
        if (!Path.IsPathFullyQualified(expanded)) return Task.FromResult<IReadOnlyList<IconImage>>([]);
        var tcs = new TaskCompletionSource<IReadOnlyList<IconImage>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { tcs.TrySetResult(ExtractAllIcons(expanded, sizePx, maxCount)); }
            catch (Exception) { tcs.TrySetResult([]); }
        }) { IsBackground = true, Name = "Tavi.IconList" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return cancellationToken.CanBeCanceled ? tcs.Task.WaitAsync(cancellationToken) : tcs.Task;
    }

    public Task<IconImage?> GetFaviconAsync(string url, int sizePx, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return Task.FromResult<IconImage?>(null);
        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            return Task.FromResult<IconImage?>(null);

        var key = ("favicon:" + uri.AbsoluteUri.ToLowerInvariant(), sizePx);
        if (_cache.Count > MaxCacheEntries) _cache.Clear();
        var task = _cache.GetOrAdd(key, _ => FetchFaviconAsync(uri, sizePx));
        return cancellationToken.CanBeCanceled ? task.WaitAsync(cancellationToken) : task;
    }

    /// <summary>
    /// The cache holds the OS load itself. Callers already show a placeholder before awaiting, so waiting for the load
    /// (bounded by <paramref name="cancellationToken"/>) delivers a slow share's icon as soon as it arrives instead of
    /// leaving the placeholder stuck until the next full rebuild. The parallelism slot is still released after
    /// <see cref="Timeout"/> so one slow share cannot stall other icons.
    /// </summary>
    private Task<IconImage?> Cached((string Key, int Size) key, Func<IconImage?> load, CancellationToken cancellationToken)
    {
        if (_cache.Count > MaxCacheEntries) _cache.Clear();
        var task = _cache.GetOrAdd(key, k => LoadAndCacheAsync(k, load));
        return cancellationToken.CanBeCanceled ? task.WaitAsync(cancellationToken) : task;
    }

    private async Task<IconImage?> LoadAndCacheAsync((string Key, int Size) key, Func<IconImage?> load)
    {
        var result = await RunOnStaThreadAsync(load).ConfigureAwait(false);
        // Transient shell/window icon failures for local paths must not stick as null for the rest of the session;
        // offline UNC shares still keep their cached failure so they are not probed on every dock render.
        if (result is null && !key.Key.StartsWith(@"\\", StringComparison.Ordinal))
            _cache.TryRemove(key, out _);
        return result;
    }

    /// <summary>
    /// Runs one OS load on its own STA thread. The parallelism slot is given back when the deadline passes, so a hung share
    /// cannot block other icons; the thread ends when the OS call returns, and its result is still stored in the cache.
    /// </summary>
    private async Task<IconImage?> RunOnStaThreadAsync(Func<IconImage?> load)
    {
        var tcs = new TaskCompletionSource<IconImage?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await _parallel.WaitAsync().ConfigureAwait(false);
        try
        {
            var thread = new Thread(() =>
            {
                try { tcs.TrySetResult(WithCom(load)); }
                catch (Exception) { tcs.TrySetResult(null); }
            }) { IsBackground = true, Name = "Tavi.IconLoader" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            await Task.WhenAny(tcs.Task, Task.Delay(Timeout)).ConfigureAwait(false);
        }
        finally
        {
            _parallel.Release();
        }

        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>
    /// High-resolution shell icon of the executable first so running pins stay crisp instead of falling back to a 16/32 px
    /// WM_GETICON. Packaged apps hosted by ApplicationFrameHost.exe are the exception: their file icon is generic, so they
    /// use the window's own icon first.
    /// </summary>
    private static IconImage? ExtractWindow(nint hwnd, string? path, int size)
    {
        var isFrameHost = !string.IsNullOrWhiteSpace(path)
            && string.Equals(Path.GetFileName(path), "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
        if (!isFrameHost && !string.IsNullOrWhiteSpace(path))
        {
            var fromFile = Extract(path, size);
            if (fromFile is not null) return fromFile;
        }

        var drawn = DrawIcon(WindowIcon(hwnd), size);
        if (drawn is not null) return drawn;
        return string.IsNullOrWhiteSpace(path) ? null : Extract(path, size);
    }

    private static nint WindowIcon(nint hwnd)
    {
        if (hwnd == 0) return 0;
        const uint WmGetIcon = 0x007F;
        const uint AbortIfHung = 2;
        if (SendMessageTimeoutW(hwnd, WmGetIcon, 1, 0, AbortIfHung, 100, out var icon) != 0 && icon != 0) return icon;
        if (SendMessageTimeoutW(hwnd, WmGetIcon, 2, 0, AbortIfHung, 100, out icon) != 0 && icon != 0) return icon;
        icon = GetClassLongPtrW(hwnd, -14);
        return icon != 0 ? icon : GetClassLongPtrW(hwnd, -34);
    }

    private static IconImage? DrawIcon(nint icon, int size)
    {
        if (icon == 0 || size <= 0) return null;
        var header = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = size, Height = -size, Planes = 1, BitCount = 32,
        };
        var screen = GetDC(0);
        var mem = CreateCompatibleDC(screen);
        var dib = CreateDIBSection(screen, ref header, 0, out var bits, 0, 0);
        if (dib == 0 || bits == 0)
        {
            if (dib != 0) NativeMethods.DeleteObject(dib);
            if (mem != 0) DeleteDC(mem);
            ReleaseDC(0, screen);
            return null;
        }

        var old = SelectObject(mem, dib);
        try
        {
            if (!DrawIconEx(mem, 0, 0, icon, size, size, 0, 0, 3)) return null;
            var pixels = new byte[size * size * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            var visible = false;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0 || pixels[i + 3] != 0)
                {
                    visible = true;
                    break;
                }
            }

            if (!visible) return null;
            var hasAlpha = false;
            for (var i = 3; i < pixels.Length; i += 4)
            {
                if (pixels[i] != 0)
                {
                    hasAlpha = true;
                    break;
                }
            }

            if (!hasAlpha)
                for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return new IconImage(size, size, pixels);
        }
        finally
        {
            SelectObject(mem, old);
            NativeMethods.DeleteObject(dib);
            DeleteDC(mem);
            ReleaseDC(0, screen);
        }
    }

    private static IconImage? Extract(string path, int size)
    {
        var ext = Path.GetExtension(path);
        // Shortcuts (.lnk / .url) carry their own explicit icon location; honour that first so pinned shortcuts show
        // their configured icon without a shortcut arrow overlay.
        if (string.Equals(ext, ".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var lnkIcon = ExtractFromLnk(path, size);
            if (lnkIcon is not null) return lnkIcon;
        }
        else if (string.Equals(ext, ".url", StringComparison.OrdinalIgnoreCase))
        {
            var urlIcon = ExtractFromUrlFile(path, size);
            if (urlIcon is not null) return urlIcon;
        }

        var shellImage = ExtractViaShellItem(path, size);
        if (shellImage is not null) return shellImage;

        // Direct PE icon resource extraction for local executables (e.g. chrome.exe) bypasses shell thumbnail cache contention.
        if (!path.StartsWith(@"\\", StringComparison.Ordinal)
            && string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase))
        {
            var fromPe = ExtractViaPrivateExtractIcons(path, 0, size);
            if (fromPe is not null) return fromPe;
        }

        // Fallback when IShellItemImageFactory fails (for example an unauthenticated or offline UNC path, or a shell
        // item without a thumbnail factory): try the real shell icon first, then the standard Windows type icon by
        // attributes/extension without touching the network.
        var direct = ExtractViaShellFileInfo(path, size, useFileAttributes: false);
        return direct ?? ExtractViaShellFileInfo(path, size, useFileAttributes: true);
    }

    private static IconImage? ExtractFromLnk(string path, int size)
    {
        if (!ShortcutResolver.TryReadIconInfoOnSta(path, out var iconPath, out var iconIndex, out var targetPath))
            return null;

        if (!string.IsNullOrWhiteSpace(iconPath) && Path.IsPathFullyQualified(iconPath))
        {
            var fromLocation = ExtractAtIndex(iconPath, iconIndex, size);
            if (fromLocation is not null) return fromLocation;
        }

        if (!string.IsNullOrWhiteSpace(targetPath) && Path.IsPathFullyQualified(targetPath))
        {
            var fromTarget = ExtractViaShellItem(targetPath, size)
                ?? (string.Equals(Path.GetExtension(targetPath), ".exe", StringComparison.OrdinalIgnoreCase)
                    ? ExtractViaPrivateExtractIcons(targetPath, 0, size)
                    : null);
            if (fromTarget is not null) return fromTarget;
        }

        return null;
    }

    private static IconImage? ExtractFromUrlFile(string path, int size)
    {
        try
        {
            if (!File.Exists(path)) return null;
            string? iconFile = null;
            string? url = null;
            var iconIndex = 0;
            foreach (var raw in File.ReadLines(path).Take(64))
            {
                var line = raw.Trim();
                if (line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase))
                    iconFile = Environment.ExpandEnvironmentVariables(line["IconFile=".Length..].Trim());
                else if (line.StartsWith("IconIndex=", StringComparison.OrdinalIgnoreCase))
                    _ = int.TryParse(line["IconIndex=".Length..].Trim(), out iconIndex);
                else if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                    url = line["URL=".Length..].Trim();
            }

            if (!string.IsNullOrWhiteSpace(iconFile) && Path.IsPathFullyQualified(iconFile))
            {
                var fromFile = ExtractAtIndex(iconFile, Math.Max(0, iconIndex), size);
                if (fromFile is not null) return fromFile;
            }

            if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return FetchFaviconAsync(uri, size).GetAwaiter().GetResult();
            }
        }
        catch (Exception)
        {
        }

        return null;
    }

    private static IconImage? ExtractAtIndex(string path, int index, int size)
    {
        if (string.Equals(Path.GetExtension(path), ".ico", StringComparison.OrdinalIgnoreCase))
            return ExtractViaPrivateExtractIcons(path, 0, size) ?? ExtractViaShellItem(path, size);

        var fromPe = ExtractViaPrivateExtractIcons(path, index, size);
        if (fromPe is not null) return fromPe;
        return index == 0 ? ExtractViaShellItem(path, size) : null;
    }

    private static IReadOnlyList<IconImage> ExtractAllIcons(string path, int size, int maxCount)
    {
        if (!File.Exists(path)) return [];
        var total = (int)PrivateExtractIconsW(path, 0, 0, 0, null, null, 0, 0);
        if (total <= 0)
        {
            var single = ExtractViaPrivateExtractIcons(path, 0, size) ?? WithCom(() => ExtractViaShellItem(path, size));
            return single is null ? [] : [single];
        }

        var count = Math.Min(total, maxCount);
        var handles = new nint[count];
        var ids = new uint[count];
        var extracted = (int)PrivateExtractIconsW(path, 0, size, size, handles, ids, (uint)count, 0);
        var list = new List<IconImage>(Math.Max(0, extracted));
        for (var i = 0; i < count; i++)
        {
            if (handles[i] == 0) continue;
            try
            {
                if (DrawIcon(handles[i], size) is { } img) list.Add(img);
            }
            finally
            {
                DestroyIcon(handles[i]);
            }
        }

        return list;
    }

    private static IconImage? ExtractViaPrivateExtractIcons(string path, int index, int size)
    {
        var icons = new nint[1];
        var ids = new uint[1];
        if (PrivateExtractIconsW(path, index, size, size, icons, ids, 1, 0) == 0 || icons[0] == 0)
            return null;
        try
        {
            return DrawIcon(icons[0], size);
        }
        finally
        {
            DestroyIcon(icons[0]);
        }
    }

    private static async Task<IconImage?> FetchFaviconAsync(Uri pageUri, int size)
    {
        try
        {
            var originIcon = new Uri(pageUri.GetLeftPart(UriPartial.Authority) + "/favicon.ico");
            var direct = await DownloadAndDecodeIconAsync(originIcon, size).ConfigureAwait(false);
            if (direct is not null) return direct;

            // Fall back to <link rel="...icon..." href="..."> in the first 64 KB of HTML.
            using var resp = await FaviconHttp.GetAsync(pageUri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var mediaType = resp.Content.Headers.ContentType?.MediaType;
            if (mediaType is not null && !mediaType.Contains("html", StringComparison.OrdinalIgnoreCase)) return null;

            await using var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var buffer = new byte[65536];
            var read = 0;
            while (read < buffer.Length)
            {
                var n = await stream.ReadAsync(buffer.AsMemory(read, buffer.Length - read)).ConfigureAwait(false);
                if (n == 0) break;
                read += n;
            }

            var html = Encoding.UTF8.GetString(buffer, 0, read);
            foreach (var href in FindIconHrefs(html))
            {
                if (!Uri.TryCreate(pageUri, href, out var iconUri)) continue;
                if (iconUri.Scheme != Uri.UriSchemeHttp && iconUri.Scheme != Uri.UriSchemeHttps) continue;
                var decoded = await DownloadAndDecodeIconAsync(iconUri, size).ConfigureAwait(false);
                if (decoded is not null) return decoded;
            }
        }
        catch (Exception)
        {
        }

        return null;
    }

    private static IEnumerable<string> FindIconHrefs(string html)
    {
        foreach (Match tag in Regex.Matches(html, @"<link\b[^>]*>", RegexOptions.IgnoreCase))
        {
            var text = tag.Value;
            var rel = Regex.Match(text, @"\brel\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase);
            if (!rel.Success) continue;
            var relVal = (rel.Groups[1].Value + rel.Groups[2].Value + rel.Groups[3].Value).ToLowerInvariant();
            if (!relVal.Contains("icon", StringComparison.Ordinal)) continue;
            var href = Regex.Match(text, @"\bhref\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase);
            if (!href.Success) continue;
            var url = System.Net.WebUtility.HtmlDecode((href.Groups[1].Value + href.Groups[2].Value + href.Groups[3].Value).Trim());
            if (!string.IsNullOrWhiteSpace(url)) yield return url;
        }
    }

    private static async Task<IconImage?> DownloadAndDecodeIconAsync(Uri uri, int size)
    {
        try
        {
            using var resp = await FaviconHttp.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            if (resp.Content.Headers.ContentLength is > 2 * 1024 * 1024) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length == 0 || bytes.Length > 2 * 1024 * 1024) return null;
            return await DecodeImageBytesAsync(bytes, size).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async Task<IconImage?> DecodeImageBytesAsync(byte[] bytes, int targetSize)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer());
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var w = decoder.PixelWidth;
        var h = decoder.PixelHeight;
        if (w == 0 || h == 0) return null;

        var transform = new BitmapTransform();
        if (targetSize > 0 && (w > targetSize || h > targetSize))
        {
            var scale = Math.Min((double)targetSize / w, (double)targetSize / h);
            transform.ScaledWidth = Math.Max(1u, (uint)Math.Round(w * scale));
            transform.ScaledHeight = Math.Max(1u, (uint)Math.Round(h * scale));
            transform.InterpolationMode = BitmapInterpolationMode.Fant;
            w = transform.ScaledWidth;
            h = transform.ScaledHeight;
        }

        var data = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            transform,
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage);
        var pixels = data.DetachPixelData();
        return pixels.Length == w * h * 4 ? new IconImage((int)w, (int)h, pixels) : null;
    }

    private static IconImage? ExtractViaShellItem(string path, int size)
    {
        nint item = 0, bitmap = 0;
        try
        {
            var iid = ShellItemImageFactoryIid;
            if (NativeMethods.SHCreateItemFromParsingName(path, 0, ref iid, out item) != 0 || item == 0) return null;
            var factory = (IShellItemImageFactory)Marshal.GetObjectForIUnknown(item);
            try
            {
                if (factory.GetImage(new SizeNative { Width = size, Height = size }, SiigbfIconOnly | SiigbfBiggerSizeOk, out bitmap) != 0 || bitmap == 0) return null;
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }

            return ReadPixels(bitmap);
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return null;
        }
        finally
        {
            if (bitmap != 0) NativeMethods.DeleteObject(bitmap);
            if (item != 0) Marshal.Release(item);
        }
    }

    private static IconImage? ExtractViaShellFileInfo(string path, int size, bool useFileAttributes)
    {
        const uint ShgfiIcon = 0x100, ShgfiLargeIcon = 0x0, ShgfiUseFileAttributes = 0x10;
        const uint FileAttributeDirectory = 0x10, FileAttributeNormal = 0x80;
        var flags = ShgfiIcon | ShgfiLargeIcon | (useFileAttributes ? ShgfiUseFileAttributes : 0);
        uint attrs = 0;
        if (useFileAttributes)
        {
            var trimmed = path.TrimEnd('\\', '/');
            attrs = string.IsNullOrEmpty(Path.GetExtension(trimmed)) ? FileAttributeDirectory : FileAttributeNormal;
        }

        if (SHGetFileInfoW(path, attrs, out var info, (uint)Marshal.SizeOf<ShFileInfo>(), flags) == 0 || info.Icon == 0)
            return null;
        try
        {
            return DrawIcon(info.Icon, size);
        }
        finally
        {
            DestroyIcon(info.Icon);
        }
    }

    private static IconImage? ReadPixels(nint bitmap)
    {
        if (NativeMethods.GetObjectW(bitmap, Marshal.SizeOf<BitmapNative>(), out var info) == 0 || info.Width <= 0 || info.Height <= 0) return null;
        var header = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = info.Width, Height = -info.Height /* top-down */, Planes = 1, BitCount = 32,
        };
        var pixels = new byte[info.Width * info.Height * 4];
        var dc = GetDC(0);
        try
        {
            if (GetDIBits(dc, bitmap, 0, (uint)info.Height, pixels, ref header, 0) == 0) return null;
        }
        finally
        {
            ReleaseDC(0, dc);
        }

        var visible = false;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0 || pixels[i + 3] != 0)
            {
                visible = true;
                break;
            }
        }

        if (!visible) return null;

        // Some icons come back without any alpha; show them opaque instead of invisible.
        var hasAlpha = false;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0)
            {
                hasAlpha = true;
                break;
            }
        }

        if (!hasAlpha)
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        return new IconImage(info.Width, info.Height, pixels);
    }

    /// <summary>
    /// A fresh thread is not the UI STA. Without COM initialization the shell returns no icon and the dock keeps its
    /// own glyph. Workspaces and Settings never call this; they stay glyphs.
    /// </summary>
    private static IconImage? WithCom(Func<IconImage?> load)
    {
        var hr = CoInitializeEx(0, CoinitApartmentThreaded);
        try
        {
            return load();
        }
        finally
        {
            if (hr is 0 or 1) CoUninitialize();
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public nint Icon;
        public int IconIndex;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint coInit);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint SHGetFileInfoW(string path, uint attributes, out ShFileInfo info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint PrivateExtractIconsW(string fileName, int iconIndex, int cxIcon, int cyIcon, [Out] nint[]? icons, [Out] uint[]? iconIds, uint count, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static extern nint GetClassLongPtrW(nint hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessageTimeoutW(nint hwnd, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(nint dc, nint bitmap, uint start, uint lines, byte[] bits, ref BitmapInfoHeader info, uint usage);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfoHeader info, uint usage, out nint bits, nint section, uint offset);
}

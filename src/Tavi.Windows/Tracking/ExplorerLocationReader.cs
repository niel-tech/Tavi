using System.Runtime.InteropServices;
using Tavi.Windows.Native;

namespace Tavi.Windows.Tracking;

/// <summary>
/// Reads the currently displayed filesystem folder path (local, mapped drive, or UNC) of open File Explorer windows
/// through the documented Shell <c>IShellWindows</c> / <c>IWebBrowserApp</c> COM API. Must be called on an STA thread.
/// Never injects into Explorer and performs no network I/O (only parses Explorer's in-memory <c>file://</c> location URL).
/// </summary>
internal static class ExplorerLocationReader
{
    private static readonly Guid ClsidShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid SidSTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IidIShellBrowser = new("000214E2-0000-0000-C000-000000000046");

    public static Dictionary<nint, string> ReadOpenFolders()
    {
        var result = new Dictionary<nint, string>();
        var activeHits = new HashSet<nint>();
        IShellWindows? shellWindows = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ClsidShellWindows);
            if (type is null) return result;
            shellWindows = Activator.CreateInstance(type) as IShellWindows;
            if (shellWindows is null) return result;

            var count = shellWindows.Count;
            for (var i = 0; i < count; i++)
            {
                object? item = null;
                try
                {
                    item = shellWindows.Item(i);
                    if (item is not IWebBrowserApp browser) continue;

                    nint hwnd;
                    string? url;
                    try
                    {
                        hwnd = unchecked((nint)browser.HWND);
                        url = browser.LocationURL;
                    }
                    catch (COMException)
                    {
                        continue;
                    }

                    if (hwnd == 0) continue;
                    var path = ParseFileUrl(url);
                    if (path is null) continue;

                    // On Windows 11 22H2+ with Explorer tabs, multiple IShellWindows entries share the same top-level HWND.
                    // Only the active tab's shell browser window is visible; prefer it over inactive tabs.
                    var isActiveTab = IsActiveTab(item);
                    if (isActiveTab)
                    {
                        result[hwnd] = path;
                        activeHits.Add(hwnd);
                    }
                    else if (!activeHits.Contains(hwnd) && !result.ContainsKey(hwnd))
                    {
                        result[hwnd] = path;
                    }
                }
                catch (COMException)
                {
                    // Explorer window closed or is in a transient state while enumerating.
                }
                catch (InvalidCastException)
                {
                }
                finally
                {
                    if (item is not null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
                }
            }
        }
        catch (COMException)
        {
            // Shell is restarting or unavailable; return whatever was collected.
        }
        catch (InvalidComObjectException)
        {
        }
        finally
        {
            if (shellWindows is not null && Marshal.IsComObject(shellWindows)) Marshal.ReleaseComObject(shellWindows);
        }

        return result;
    }

    internal static string? ParseFileUrl(string? locationUrl)
    {
        if (string.IsNullOrWhiteSpace(locationUrl)) return null;
        if (!Uri.TryCreate(locationUrl, UriKind.Absolute, out var uri) || !uri.IsFile) return null;
        var local = uri.LocalPath;
        return string.IsNullOrWhiteSpace(local) ? null : local;
    }

    private static bool IsActiveTab(object browserItem)
    {
        if (browserItem is not IServiceProvider sp) return true;
        var guidService = SidSTopLevelBrowser;
        var riid = IidIShellBrowser;
        if (sp.QueryService(ref guidService, ref riid, out var ptr) != 0 || ptr == 0) return true;
        try
        {
            var browser = (IShellBrowser)Marshal.GetObjectForIUnknown(ptr);
            try
            {
                return browser.GetWindow(out var tabHwnd) == 0 && tabHwnd != 0 && NativeMethods.IsWindowVisible(tabHwnd);
            }
            finally
            {
                if (Marshal.IsComObject(browser)) Marshal.ReleaseComObject(browser);
            }
        }
        catch (COMException)
        {
            return true;
        }
        finally
        {
            Marshal.Release(ptr);
        }
    }

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindows
    {
        int Count { [DispId(1610743808)] get; }
        [DispId(0)]
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object? Item([In, MarshalAs(UnmanagedType.Struct)] object index);
    }

    [ComImport, Guid("0002DF05-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IWebBrowserApp
    {
        [DispId(100)] void GoBack();
        [DispId(101)] void GoForward();
        [DispId(102)] void GoHome();
        [DispId(103)] void GoSearch();
        [DispId(104)] void Navigate([In] string url, [In] ref object flags, [In] ref object targetFrameName, [In] ref object postData, [In] ref object headers);
        [DispId(-550)] void Refresh();
        [DispId(105)] void Refresh2([In] ref object level);
        [DispId(106)] void Stop();
        object Application { [DispId(200)] [return: MarshalAs(UnmanagedType.IDispatch)] get; }
        object Parent { [DispId(201)] [return: MarshalAs(UnmanagedType.IDispatch)] get; }
        object Container { [DispId(202)] [return: MarshalAs(UnmanagedType.IDispatch)] get; }
        object Document { [DispId(203)] [return: MarshalAs(UnmanagedType.IDispatch)] get; }
        bool TopLevelContainer { [DispId(204)] get; }
        string Type { [DispId(205)] get; }
        int Left { [DispId(206)] get; [DispId(206)] set; }
        int Top { [DispId(207)] get; [DispId(207)] set; }
        int Width { [DispId(208)] get; [DispId(208)] set; }
        int Height { [DispId(209)] get; [DispId(209)] set; }
        string LocationName { [DispId(210)] get; }
        string LocationURL { [DispId(211)] get; }
        bool Busy { [DispId(212)] get; }
        [DispId(300)] void Quit();
        [DispId(301)] void ClientToWindow(ref int pcx, ref int pcy);
        [DispId(302)] void PutProperty([In] string property, [In] object vtValue);
        [DispId(303)] object GetProperty([In] string property);
        string Name { [DispId(0)] get; }
        long HWND { [DispId(-515)] get; }
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig]
        int QueryService(ref Guid guidService, ref Guid riid, out nint ppvObject);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        [PreserveSig]
        int GetWindow(out nint phwnd);
    }
}

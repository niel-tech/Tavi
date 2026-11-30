using System.Runtime.InteropServices;
using Microsoft.Win32;

// S01 spike: validates a hypothesised IVirtualDesktopManagerInternal layout for Windows 11 build 22000 against an
// independent ground truth (HKCU ...\Explorer\VirtualDesktops).
// Modes: probe (read only) | mutate (create/rename/switch/remove ONE temporary desktop) | watch <seconds>.
// The IIDs are the ones Windows itself registers under HKCR\Interface on this build.

[ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IServiceProvider10
{
    [return: MarshalAs(UnmanagedType.IUnknown)]
    object QueryService(ref Guid service, ref Guid riid);
}

[ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IObjectArray
{
    void GetCount(out int count);
    void GetAt(int index, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object obj);
}

// HSTRING returns are raw IntPtr because UnmanagedType.HString does not exist in .NET (Core).
[ComImport, Guid("536D3495-B208-4CC9-AE26-DE8111275BF8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVirtualDesktop
{
    [PreserveSig] int IsViewVisible(IntPtr view, out int visible);
    [PreserveSig] int GetId(out Guid id);
    [PreserveSig] int Unknown5(out IntPtr p);
    [PreserveSig] int GetName(out IntPtr hstring);
    [PreserveSig] int GetWallpaperPath(out IntPtr hstring);
}

// Validated for slots 3-8 against the registry ground truth: no GetAllCurrentDesktops between GetCurrentDesktop and
// GetDesktops (that slot exists from build 22621). Slots 9-15 follow the common relative order of all reviewed sources.
[ComImport, Guid("B2F925B9-5A0F-4D2E-9F4D-2B1507593C10"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVirtualDesktopManagerInternal22000
{
    [PreserveSig] int GetCount(IntPtr hWndOrMon, out int count);                                            // 3
    [PreserveSig] int MoveViewToDesktop(IntPtr view, IVirtualDesktop desktop);                              // 4
    [PreserveSig] int CanViewMoveDesktops(IntPtr view, out int can);                                        // 5
    [PreserveSig] int GetCurrentDesktop(IntPtr hWndOrMon, out IVirtualDesktop desktop);                     // 6
    [PreserveSig] int GetDesktops(IntPtr hWndOrMon, out IObjectArray desktops);                             // 7
    [PreserveSig] int GetAdjacentDesktop(IVirtualDesktop from, int direction, out IVirtualDesktop desktop); // 8
    [PreserveSig] int SwitchDesktop(IntPtr hWndOrMon, IVirtualDesktop desktop);                             // 9
    [PreserveSig] int CreateDesktop(IntPtr hWndOrMon, out IVirtualDesktop desktop);                         // 10
    [PreserveSig] int MoveDesktop(IVirtualDesktop desktop, IntPtr hWndOrMon, int index);                    // 11
    [PreserveSig] int RemoveDesktop(IVirtualDesktop remove, IVirtualDesktop fallback);                      // 12
    [PreserveSig] int FindDesktop(ref Guid id, out IVirtualDesktop desktop);                                // 13
    [PreserveSig] int GetDesktopSwitchIncludeExcludeViews(IVirtualDesktop d, out IObjectArray a, out IObjectArray b); // 14
    [PreserveSig] int SetDesktopName(IVirtualDesktop desktop, IntPtr hstring);                              // 15
}

[ComImport, Guid("0CD45E71-D927-4F15-8B0A-8FEF525337BF"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVirtualDesktopNotificationService
{
    [PreserveSig] int Register(IVirtualDesktopNotification notification, out uint cookie);
    [PreserveSig] int Unregister(uint cookie);
}

// Sink used as an invalidation signal only: every parameter is an opaque IntPtr and is never dereferenced, so a wrong
// guess about the argument layout cannot crash this process or explorer. State is re-read via the validated queries.
[ComImport, Guid("CD403E52-DEED-4C13-B437-B98380F2B1E8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVirtualDesktopNotification
{
    [PreserveSig] int Slot3(IntPtr a, IntPtr b, IntPtr c, IntPtr d);   // Created
    [PreserveSig] int Slot4(IntPtr a, IntPtr b, IntPtr c, IntPtr d);   // DestroyBegin
    [PreserveSig] int Slot5(IntPtr a, IntPtr b, IntPtr c, IntPtr d);   // DestroyFailed
    [PreserveSig] int Slot6(IntPtr a, IntPtr b, IntPtr c, IntPtr d);   // Destroyed
    [PreserveSig] int Slot7(IntPtr a, IntPtr b, IntPtr c, IntPtr d);   // (IsPerMonitorChanged)
    [PreserveSig] int Slot8(IntPtr a, IntPtr b, IntPtr c, IntPtr d);   // Moved
    [PreserveSig] int Slot9(IntPtr a, IntPtr b, IntPtr c, IntPtr d);   // Renamed
    [PreserveSig] int Slot10(IntPtr a, IntPtr b, IntPtr c, IntPtr d);  // ViewVirtualDesktopChanged
    [PreserveSig] int Slot11(IntPtr a, IntPtr b, IntPtr c, IntPtr d);  // CurrentVirtualDesktopChanged
    [PreserveSig] int Slot12(IntPtr a, IntPtr b, IntPtr c, IntPtr d);  // WallpaperChanged
}

[ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IVirtualDesktopManager
{
    [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr topLevelWindow, out int onCurrent);
    [PreserveSig] int GetWindowDesktopId(IntPtr topLevelWindow, out Guid desktopId);
    [PreserveSig] int MoveWindowToDesktop(IntPtr topLevelWindow, ref Guid desktopId);
}

[ClassInterface(ClassInterfaceType.None)]
internal sealed class Sink : IVirtualDesktopNotification
{
    public readonly List<string> Events = new();
    private int R(string n, IntPtr view)
    {
        // Slot 10 (view moved) fires for any window change; keep it out of the log noise but count it.
        lock (Events) Events.Add($"{n}@{DateTime.Now:HH:mm:ss.fff}");
        return 0;
    }
    public int Slot3(IntPtr a, IntPtr b, IntPtr c, IntPtr d) => R("Created", a);
    public int Slot4(IntPtr a, IntPtr b, IntPtr c, IntPtr d) => R("DestroyBegin", a);
    public int Slot5(IntPtr a, IntPtr b, IntPtr c, IntPtr d) => R("DestroyFailed", a);
    public int Slot6(IntPtr a, IntPtr b, IntPtr c, IntPtr d) => R("Destroyed", a);
    public int Slot7(IntPtr a, IntPtr b, IntPtr c, IntPtr d) => R("Slot7", a);
    public int Slot8(IntPtr a, IntPtr b, IntPtr c, IntPtr d) => R("Moved", a);
    public int Slot9(IntPtr a, IntPtr b, IntPtr c, IntPtr d) => R("Renamed", a);
    public int Slot10(IntPtr a, IntPtr b, IntPtr c, IntPtr d) => R("ViewChanged", a);
    public int Slot11(IntPtr a, IntPtr b, IntPtr c, IntPtr d) => R("CurrentChanged", a);
    public int Slot12(IntPtr a, IntPtr b, IntPtr c, IntPtr d) => R("WallpaperChanged", a);
}

internal static class Program
{
    [DllImport("combase.dll")] private static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr hstring);
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string s, int length, out IntPtr hstring);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    private static IVirtualDesktopManagerInternal22000 _mgr = null!;
    private static readonly Guid DesktopIid = typeof(IVirtualDesktop).GUID;

    private static string FromHString(IntPtr h)
    {
        if (h == IntPtr.Zero) return "";
        try { var p = WindowsGetStringRawBuffer(h, out var len); return Marshal.PtrToStringUni(p, (int)len) ?? ""; }
        finally { WindowsDeleteString(h); }
    }

    private static (List<Guid> ids, Guid current) RegistryTruth()
    {
        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops")!;
        var b = (byte[])k.GetValue("VirtualDesktopIDs")!;
        return (Enumerable.Range(0, b.Length / 16).Select(i => new Guid(b.AsSpan(i * 16, 16))).ToList(),
                new Guid((byte[])k.GetValue("CurrentVirtualDesktop")!));
    }

    private static List<(Guid id, string name, IVirtualDesktop d)> List()
    {
        Check(_mgr.GetDesktops(IntPtr.Zero, out var arr), "GetDesktops");
        arr.GetCount(out var n);
        var r = new List<(Guid, string, IVirtualDesktop)>();
        var g = DesktopIid;
        for (var i = 0; i < n; i++)
        {
            arr.GetAt(i, ref g, out var o);
            var d = (IVirtualDesktop)o;
            d.GetId(out var id); d.GetName(out var hn);
            r.Add((id, FromHString(hn), d));
        }
        return r;
    }

    private static Guid Current()
    {
        Check(_mgr.GetCurrentDesktop(IntPtr.Zero, out var cur), "GetCurrentDesktop");
        cur.GetId(out var id);
        return id;
    }

    private static void Check(int hr, string what) { if (hr != 0) throw new COMException($"{what} failed", hr); }

    [STAThread]
    private static int Main(string[] args)
    {
        var mode = args.FirstOrDefault() ?? "probe";
        Console.WriteLine($"OS build {Environment.OSVersion.Version.Build}, mode={mode}");
        var shell = (IServiceProvider10)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239"))!)!;
        var svc = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B");
        var iid = typeof(IVirtualDesktopManagerInternal22000).GUID;
        _mgr = (IVirtualDesktopManagerInternal22000)shell.QueryService(ref svc, ref iid);

        var (truthIds, truthCur) = RegistryTruth();
        var list = List();
        Console.WriteLine($"registry : count={truthIds.Count} current={truthCur}");
        Console.WriteLine($"adapter  : count={list.Count} current={Current()}  matches={list.Select(x => x.id).SequenceEqual(truthIds) && Current() == truthCur}");

        // Documented API: window -> desktop query.
        var vdm = (IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A"))!)!;
        var hwnd = GetForegroundWindow();
        var hr1 = vdm.GetWindowDesktopId(hwnd, out var wd);
        var hr2 = vdm.IsWindowOnCurrentVirtualDesktop(hwnd, out var onCur);
        Console.WriteLine($"documented IVirtualDesktopManager: hwnd=0x{hwnd:X} GetWindowDesktopId=0x{hr1:X8} {wd} IsOnCurrent=0x{hr2:X8} {onCur}");

        var fid = list[0].id;
        Console.WriteLine($"FindDesktop(known id) hr=0x{_mgr.FindDesktop(ref fid, out var f):X8} idmatch={(f != null && Id(f) == fid)}");

        switch (mode)
        {
            case "mutate": Mutate(); break;
            case "watch": Watch(int.Parse(args.ElementAtOrDefault(1) ?? "20")); break;
        }
        return 0;
    }

    private static Guid Id(IVirtualDesktop d) { d.GetId(out var id); return id; }

    private static (Sink sink, IVirtualDesktopNotificationService svc, uint cookie) Subscribe()
    {
        var shell = (IServiceProvider10)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239"))!)!;
        var clsid = new Guid("A501FDEC-4A09-464C-AE4E-1B9C21B84918");
        var iid = typeof(IVirtualDesktopNotificationService).GUID;
        var svc = (IVirtualDesktopNotificationService)shell.QueryService(ref clsid, ref iid);
        var sink = new Sink();
        Check(svc.Register(sink, out var cookie), "Register notifications");
        Console.WriteLine($"notification service registered, cookie={cookie}");
        return (sink, svc, cookie);
    }

    private static void Watch(int seconds)
    {
        var (sink, svc, cookie) = Subscribe();
        Console.WriteLine($"watching {seconds}s - switch desktops externally (Ctrl+Win+Left/Right)...");
        var end = DateTime.UtcNow.AddSeconds(seconds);
        var lastCur = Current();
        while (DateTime.UtcNow < end)
        {
            Thread.Sleep(100); // pumps COM messages on the STA thread
            var c = Current();
            if (c != lastCur) { Console.WriteLine($"  state re-read: current {lastCur.ToString()[..8]} -> {c.ToString()[..8]}"); lastCur = c; }
        }
        Console.WriteLine("events: " + string.Join(" | ", Snapshot(sink)));
        svc.Unregister(cookie);
    }

    private static List<string> Snapshot(Sink s) { lock (s.Events) return s.Events.Where(e => !e.StartsWith("ViewChanged")).ToList(); }

    private static void Mutate()
    {
        var (sink, svc, cookie) = Subscribe();
        var original = Current();
        var before = List();
        var originalDesktop = before.First(x => x.id == original).d;
        Console.WriteLine($"original={original} count={before.Count}");
        IVirtualDesktop? temp = null;
        try
        {
            Check(_mgr.CreateDesktop(IntPtr.Zero, out temp), "CreateDesktop");
            Thread.Sleep(500);
            var tempId = Id(temp);
            var (t1, _) = RegistryTruth();
            Console.WriteLine($"[OK] Create: id={tempId} count now {List().Count} registry has it: {t1.Contains(tempId)}");

            WindowsCreateString("Tavi-S01-Temp", 13, out var hs);
            var hrName = _mgr.SetDesktopName(temp, hs);
            Thread.Sleep(300);
            temp.GetName(out var hn);
            Console.WriteLine($"[{(hrName == 0 ? "OK" : "HR")}] Rename: hr=0x{hrName:X8} readback='{FromHString(hn)}'");

            Check(_mgr.SwitchDesktop(IntPtr.Zero, temp), "SwitchDesktop(temp)");
            Thread.Sleep(900);
            Console.WriteLine($"[OK] Switch to temp: current={Current()} registry current={RegistryTruth().current}");

            Check(_mgr.SwitchDesktop(IntPtr.Zero, originalDesktop), "SwitchDesktop(original)");
            Thread.Sleep(900);
            Console.WriteLine($"[OK] Switch back: current={Current()} equalsOriginal={Current() == original}");

            Check(_mgr.RemoveDesktop(temp, originalDesktop), "RemoveDesktop(temp)");
            temp = null;
            Thread.Sleep(600);
            var after = List();
            Console.WriteLine($"[OK] Remove: count={after.Count} registry={RegistryTruth().ids.Count} restored={after.Select(x => x.id).SequenceEqual(before.Select(x => x.id))}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FAIL] {ex.GetType().Name}: 0x{ex.HResult:X8} {ex.Message}");
        }
        finally
        {
            // Safety net: never leave the user on or with the temporary desktop.
            try { if (Current() != original) _mgr.SwitchDesktop(IntPtr.Zero, originalDesktop); } catch { }
            try { if (temp != null) _mgr.RemoveDesktop(temp, originalDesktop); } catch { }
        }
        Thread.Sleep(300);
        Console.WriteLine("events: " + string.Join(" | ", Snapshot(sink)));
        svc.Unregister(cookie);
    }
}

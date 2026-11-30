using System.Runtime.InteropServices;
using System.Text;
using Tavi.Core;
using Tavi.Windows.Native;

namespace Tavi.Windows.Launching;

[ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellLinkW
{
    [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int chars, nint findData, uint flags);
    [PreserveSig] int GetIDList(out nint idList);
    [PreserveSig] int SetIDList(nint idList);
    [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int chars);
    [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
    [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int chars);
    [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string text);
    [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int chars);
    [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string text);
    [PreserveSig] int GetHotkey(out short hotkey);
    [PreserveSig] int SetHotkey(short hotkey);
    [PreserveSig] int GetShowCmd(out int command);
    [PreserveSig] int SetShowCmd(int command);
    [PreserveSig] int GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int chars, out int index);
    [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
    [PreserveSig] int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
    [PreserveSig] int Resolve(nint hwnd, uint flags);
    [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
}

[ComImport, Guid("0000010B-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPersistFileCom
{
    [PreserveSig] int GetClassID(out Guid classId);
    [PreserveSig] int IsDirty();
    [PreserveSig] int Load([MarshalAs(UnmanagedType.LPWStr)] string fileName, int mode);
    [PreserveSig] int Save([MarshalAs(UnmanagedType.LPWStr)] string fileName, bool remember);
    [PreserveSig] int SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string fileName);
    [PreserveSig] int GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string fileName);
}

public sealed record ResolvedShortcut(string Target, IReadOnlyList<string> Arguments, string? WorkingDirectory);

/// <summary>Reads the target of a .lnk without executing it. Used when a shortcut must run elevated or as another identity.</summary>
public static class ShortcutResolver
{
    private static readonly Guid ShellLinkClsid = new("00021401-0000-0000-C000-000000000046");
    private const uint SlrNoUi = 0x1, SlrNoSearch = 0x10, SlrNoTrack = 0x20;

    public static Task<Result<ResolvedShortcut>> ResolveAsync(string path, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<Result<ResolvedShortcut>>(TaskCreationOptions.RunContinuationsAsynchronously);
        // A fresh STA thread: the shell link object is apartment-threaded and the target may be on a slow share.
        var thread = new Thread(() => tcs.SetResult(ResolveOnSta(path))) { IsBackground = true, Name = "Tavi.ShortcutResolver" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
    }

    private static Result<ResolvedShortcut> ResolveOnSta(string path)
    {
        object? link = null;
        try
        {
            link = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLinkClsid)!);
            var load = ((IPersistFileCom)link!).Load(path, 0);
            if (load != 0) return Result<ResolvedShortcut>.Fail("unreadable", "The shortcut could not be read.", load);

            var shellLink = (IShellLinkW)link;
            shellLink.Resolve(0, SlrNoUi | SlrNoSearch | SlrNoTrack);
            var target = new StringBuilder(2048);
            shellLink.GetPath(target, target.Capacity, 0, 0);
            if (target.Length == 0)
                return Result<ResolvedShortcut>.Fail("noTarget", "This shortcut does not point to a file path and cannot run elevated or as another user.");
            var arguments = new StringBuilder(8192);
            shellLink.GetArguments(arguments, arguments.Capacity);
            var directory = new StringBuilder(2048);
            shellLink.GetWorkingDirectory(directory, directory.Capacity);
            return Result<ResolvedShortcut>.Ok(new ResolvedShortcut(target.ToString(), SplitArguments(arguments.ToString()), directory.Length == 0 ? null : directory.ToString()));
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return Result<ResolvedShortcut>.Fail("com", "The shortcut could not be resolved.", ex.HResult);
        }
        finally
        {
            if (link is not null) Marshal.ReleaseComObject(link);
        }
    }

    /// <summary>
    /// Reads the explicit icon location and target path of a .lnk file without executing or resolving it over the network.
    /// Must be called on an STA thread with COM initialized.
    /// </summary>
    internal static bool TryReadIconInfoOnSta(string path, out string? iconPath, out int iconIndex, out string? targetPath)
    {
        iconPath = null;
        iconIndex = 0;
        targetPath = null;
        object? link = null;
        try
        {
            link = Activator.CreateInstance(Type.GetTypeFromCLSID(ShellLinkClsid)!);
            if (((IPersistFileCom)link!).Load(path, 0) != 0) return false;
            var shellLink = (IShellLinkW)link;
            var iconBuf = new StringBuilder(2048);
            if (shellLink.GetIconLocation(iconBuf, iconBuf.Capacity, out var idx) == 0 && iconBuf.Length > 0)
            {
                iconPath = Environment.ExpandEnvironmentVariables(iconBuf.ToString().Trim());
                iconIndex = idx;
            }

            var targetBuf = new StringBuilder(2048);
            if (shellLink.GetPath(targetBuf, targetBuf.Capacity, 0, 0) == 0 && targetBuf.Length > 0)
                targetPath = Environment.ExpandEnvironmentVariables(targetBuf.ToString().Trim());

            return iconPath is not null || targetPath is not null;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return false;
        }
        finally
        {
            if (link is not null) Marshal.ReleaseComObject(link);
        }
    }

    /// <summary>Uses the OS parser (CommandLineToArgvW) so the list matches what the target program would receive.</summary>
    private static IReadOnlyList<string> SplitArguments(string arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments)) return [];
        // The first element of the parsed line is the program name; a placeholder keeps the real arguments intact.
        var argv = NativeMethods.CommandLineToArgvW("x " + arguments, out var count);
        if (argv == 0) return [];
        try
        {
            var result = new List<string>();
            for (var i = 1; i < count; i++) result.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * nint.Size)) ?? "");
            return result;
        }
        finally
        {
            NativeMethods.LocalFree(argv);
        }
    }
}

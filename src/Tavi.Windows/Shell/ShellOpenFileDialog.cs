using System.Runtime.InteropServices;

namespace Tavi.Windows.Shell;

/// <summary>
/// Modal file-open dialog. A selected shortcut is the <c>.lnk</c> file itself
/// (<c>FOS_NODEREFERENCELINKS</c>), so the caller stores and later shell-opens that shortcut.
/// Must run on an STA thread; the WinUI UI thread is one. Null means the user cancelled.
/// </summary>
public static class ShellOpenFileDialog
{
    private const uint ClsCtxInProcServer = 1;
    private const uint FosForceFileSystem = 0x40;
    private const uint FosNoDereferenceLinks = 0x100000;
    private const uint SigdnFileSystemPath = 0x80058000;
    private const int HresultCancelled = unchecked((int)0x800704C7);

    private static readonly Guid FileOpenDialogClsid = new("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7");
    private static readonly Guid FileOpenDialogIid = new("D57C7288-D4AD-4768-BE02-9D969532D960");

    /// <summary>Options after the shortcut policy is applied. Does not show the dialog. STA only.</summary>
    internal static uint OptionsAfterPolicy() => UseDialog(dialog =>
    {
        Check(dialog.GetOptions(out var options));
        Check(dialog.SetOptions(options | FosForceFileSystem | FosNoDereferenceLinks));
        Check(dialog.GetOptions(out var applied));
        return applied;
    });

    public static string? Pick(nint owner, IReadOnlyList<string>? extensions) => UseDialog(dialog =>
    {
        var filters = BuildFilters(extensions);
        if (filters.Length > 0) Check(dialog.SetFileTypes((uint)filters.Length, filters));

        // Without this flag the shell replaces a chosen .lnk with its target before returning,
        // so the new entry would launch that program instead of the shortcut.
        Check(dialog.GetOptions(out var options));
        Check(dialog.SetOptions(options | FosForceFileSystem | FosNoDereferenceLinks));

        var shown = dialog.Show(owner);
        if (shown == HresultCancelled) return null;
        Check(shown);

        Check(dialog.GetResult(out var item));
        try
        {
            Check(item.GetDisplayName(SigdnFileSystemPath, out var path));
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }
        finally
        {
            Marshal.ReleaseComObject(item);
        }
    });

    private static T UseDialog<T>(Func<IFileOpenDialog, T> body)
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
            throw new InvalidOperationException("The file dialog must be used on an STA thread.");

        var clsid = FileOpenDialogClsid;
        var iid = FileOpenDialogIid;
        var hr = CoCreateInstance(ref clsid, 0, ClsCtxInProcServer, ref iid, out var dialogPtr);
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);

        try
        {
            var dialog = (IFileOpenDialog)Marshal.GetObjectForIUnknown(dialogPtr);
            try
            {
                return body(dialog);
            }
            finally
            {
                Marshal.ReleaseComObject(dialog);
            }
        }
        finally
        {
            Marshal.Release(dialogPtr);
        }
    }

    private static FilterSpec[] BuildFilters(IReadOnlyList<string>? extensions)
    {
        if (extensions is null || extensions.Count == 0) return [];
        var filters = new List<FilterSpec>(extensions.Count);
        foreach (var raw in extensions)
        {
            var ext = raw.Trim();
            if (ext.Length == 0 || ext is "*" or "*.*" or ".*")
            {
                filters.Add(new FilterSpec("*.*", "*.*"));
                continue;
            }

            if (!ext.StartsWith('.')) ext = "." + ext;
            var spec = "*" + ext;
            filters.Add(new FilterSpec(spec, spec));
        }

        return filters.ToArray();
    }

    private static void Check(int hr)
    {
        if (hr < 0) Marshal.ThrowExceptionForHR(hr);
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(ref Guid clsid, nint outer, uint context, ref Guid iid, out nint instance);

    [ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        [PreserveSig] int Show(nint owner);
        [PreserveSig] int SetFileTypes(uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] FilterSpec[] specs);
        [PreserveSig] int SetFileTypeIndex(uint index);
        [PreserveSig] int GetFileTypeIndex(out uint index);
        [PreserveSig] int Advise(nint events, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOptions(uint options);
        [PreserveSig] int GetOptions(out uint options);
        [PreserveSig] int SetDefaultFolder(nint item);
        [PreserveSig] int SetFolder(nint item);
        [PreserveSig] int GetFolder(out nint item);
        [PreserveSig] int GetCurrentSelection(out nint item);
        [PreserveSig] int SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
        [PreserveSig] int SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
        [PreserveSig] int SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
        [PreserveSig] int GetResult(out IShellItem item);
    }

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint bindContext, ref Guid handler, ref Guid iid, out nint result);
        [PreserveSig] int GetParent(out IShellItem parent);
        [PreserveSig] int GetDisplayName(uint sigdn, [MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IShellItem other, uint hint, out int order);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FilterSpec
    {
        public string Name;
        public string Spec;

        public FilterSpec(string name, string spec)
        {
            Name = name;
            Spec = spec;
        }
    }
}

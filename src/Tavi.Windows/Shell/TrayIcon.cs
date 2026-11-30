using System.Runtime.InteropServices;

namespace Tavi.Windows.Shell;

public sealed record TrayMenuItem(int Id, string Text, bool Enabled = true, bool Checked = false, bool Separator = false);

/// <summary>
/// Notification-area icon with a native popup menu. This is the recovery path of last resort (docs/04): it must work
/// even if the dock geometry is invalid or the dock is hidden, so it depends on nothing but a message-only window.
/// The icon is re-added when Explorer restarts (TaskbarCreated). Must be created and disposed on the UI thread.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const uint WmApp = 0x8000, CallbackMessage = WmApp + 1;
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4;
    private const uint NifMessage = 1, NifIcon = 2, NifTip = 4;
    private const int WmContextMenu = 0x7B, WmDestroy = 0x2, WmHotKey = 0x312, WmCommand = 0x111;
    private const int NinSelect = 0x400, NinKeySelect = 0x401, WmLButtonDblClk = 0x203;
    private const uint TpmRightButton = 0x2, TpmReturnCmd = 0x100, MfString = 0, MfSeparator = 0x800, MfGrayed = 1, MfChecked = 8;
    private static readonly nint HwndMessage = new(-3);

    private readonly Func<IReadOnlyList<TrayMenuItem>> _menu;
    private readonly Action<int> _command;
    private readonly Action _primaryAction;
    private readonly WndProc _wndProc;
    private readonly Dictionary<int, Action> _hotKeys = [];
    private readonly uint _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
    private readonly string _tooltip;
    private readonly nint _icon;
    private nint _hwnd;
    private bool _added;

    public TrayIcon(string tooltip, string iconFile, Func<IReadOnlyList<TrayMenuItem>> menu, Action<int> command, Action primaryAction)
    {
        _tooltip = tooltip.Length > 127 ? tooltip[..127] : tooltip;
        _menu = menu;
        _command = command;
        _primaryAction = primaryAction;
        _wndProc = Handle;

        var instance = GetModuleHandleW(null);
        var className = "Tavi.TrayWindow." + Environment.ProcessId;
        var wc = new WndClassEx { Size = (uint)Marshal.SizeOf<WndClassEx>(), WndProc = _wndProc, Instance = instance, ClassName = className };
        if (RegisterClassExW(ref wc) == 0) throw new InvalidOperationException("Tray window class registration failed.");
        _hwnd = CreateWindowExW(0, className, "Tavi", 0, 0, 0, 0, 0, HwndMessage, 0, instance, 0);
        if (_hwnd == 0) throw new InvalidOperationException("Tray window creation failed.");

        _icon = ExtractIcon(iconFile);
        AddIcon();
    }

    private static nint ExtractIcon(string file)
    {
        var small = new nint[1];
        return ExtractIconExW(file, 0, null, small, 1) > 0 ? small[0] : 0;
    }

    public nint WindowHandle => _hwnd;

    /// <summary>Registers a global shortcut (for example Ctrl+Alt+T). Returns false when another program owns it; never throws.</summary>
    public bool RegisterHotKey(int id, uint modifiers, uint virtualKey, Action action)
    {
        if (!RegisterHotKeyNative(_hwnd, id, modifiers | 0x4000 /* MOD_NOREPEAT */, virtualKey)) return false;
        _hotKeys[id] = action;
        return true;
    }

    private void AddIcon()
    {
        var data = NewData();
        data.Flags = NifMessage | NifIcon | NifTip;
        data.CallbackMessage = CallbackMessage;
        data.Icon = _icon;
        data.Tip = _tooltip;
        _added = ShellNotifyIconW(NimAdd, ref data);
        if (!_added) return;
        data.TimeoutOrVersion = 4; // NOTIFYICON_VERSION_4: keyboard activation and context-menu messages
        ShellNotifyIconW(NimSetVersion, ref data);
    }

    public void SetTooltip(string text)
    {
        var data = NewData();
        data.Flags = NifTip;
        data.Tip = text.Length > 127 ? text[..127] : text;
        ShellNotifyIconW(NimModify, ref data);
    }

    private NotifyIconData NewData() => new() { Size = (uint)Marshal.SizeOf<NotifyIconData>(), Hwnd = _hwnd, Id = 1 };

    private nint Handle(nint hwnd, uint message, nint wParam, nint lParam)
    {
        if (message == CallbackMessage)
        {
            var evt = (int)(lParam & 0xFFFF);
            if (evt is NinSelect or NinKeySelect or WmLButtonDblClk) _primaryAction();
            else if (evt == WmContextMenu) ShowMenu();
            return 0;
        }

        if (message == WmHotKey)
        {
            if (_hotKeys.TryGetValue((int)wParam, out var action)) action();
            return 0;
        }

        // Explorer restarted: the notification area is empty again, so the icon is added again (docs/03 shell restart).
        if (message == _taskbarCreated)
        {
            _added = false;
            AddIcon();
            return 0;
        }

        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        var items = _menu();
        var menu = CreatePopupMenu();
        try
        {
            foreach (var item in items)
            {
                if (item.Separator) AppendMenuW(menu, MfSeparator, 0, null);
                else AppendMenuW(menu, MfString | (item.Enabled ? 0u : MfGrayed) | (item.Checked ? MfChecked : 0u), (nuint)item.Id, item.Text);
            }

            GetCursorPos(out var point);
            // The window must be foreground for the menu to close when the user clicks elsewhere (documented TrackPopupMenu behaviour).
            SetForegroundWindow(_hwnd);
            var chosen = TrackPopupMenuEx(menu, TpmRightButton | TpmReturnCmd, point.X, point.Y, _hwnd, 0);
            PostMessageW(_hwnd, 0 /* WM_NULL */, 0, 0);
            if (chosen > 0) _command(chosen);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        if (_hwnd == 0) return;
        foreach (var id in _hotKeys.Keys) UnregisterHotKey(_hwnd, id);
        _hotKeys.Clear();
        if (_added)
        {
            var data = NewData();
            ShellNotifyIconW(NimDelete, ref data);
        }

        if (_icon != 0) DestroyIcon(_icon);
        DestroyWindow(_hwnd);
        _hwnd = 0;
    }

    private delegate nint WndProc(nint hwnd, uint message, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size, Style;
        public WndProc WndProc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public nint IconSmall;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Hwnd;
        public uint Id, Flags, CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint TimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid GuidItem;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WndClassEx wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(int exStyle, string className, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint DefWindowProcW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(nint menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint parameters);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "RegisterHotKey")] private static extern bool RegisterHotKeyNative(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd, int id);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)] private static extern bool ShellNotifyIconW(uint message, ref NotifyIconData data);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint ExtractIconExW(string file, int index, nint[]? large, nint[]? small, uint count);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
}

using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Windowing;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Tavi.Application.Ports;
using Tavi.Core.Geometry;
using Tavi.Core.Model;
using WinRT.Interop;

namespace Tavi.App.Infrastructure;

internal static class AutomationHelper
{
    public static void Name(DependencyObject element, string name) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(element, name);
}

internal static class UiHelpers
{
    public static nint HandleOf(Window window) => WindowNative.GetWindowHandle(window);

    /// <summary>
    /// Borderless always-on-top surface without taskbar button or Alt+Tab entry (dock, popups). The dock additionally
    /// refuses activation so a click never takes focus from the user's application; popups must be activatable to get keys.
    /// </summary>
    public static void MakeSurface(Window window, bool noActivate, bool nativeRoundCorners = false)
    {
        if (window.AppWindow.Presenter is OverlappedPresenter p)
        {
            p.SetBorderAndTitleBar(false, false);
            p.IsResizable = false;
            p.IsMinimizable = false;
            p.IsMaximizable = false;
            p.IsAlwaysOnTop = true;
        }

        window.AppWindow.IsShownInSwitchers = false;
        Tavi.Windows.WindowShaping.MakeToolWindow(HandleOf(window), noActivate);
        if (nativeRoundCorners)
            Tavi.Windows.WindowShaping.EnableNativeRounding(HandleOf(window));
        else
            Tavi.Windows.WindowShaping.RemoveSystemFrame(HandleOf(window));
    }
    /// <summary>Segoe Fluent / MDL2 glyph used while a shell icon is loading, unavailable (offline share) or not applicable (URL, group).</summary>
    /// <summary>Physical-pixel screen rectangle of an element. The windows here are borderless, so client origin equals window origin.</summary>
    public static RectPx ScreenRect(FrameworkElement element, Window owner)
    {
        var origin = element.TransformToVisual(null).TransformPoint(new global::Windows.Foundation.Point(0, 0));
        var scale = element.XamlRoot.RasterizationScale;
        var window = Tavi.Windows.WindowShaping.GetWindowRect(HandleOf(owner));
        var left = window.Left + (int)Math.Round(origin.X * scale);
        var top = window.Top + (int)Math.Round(origin.Y * scale);
        return new RectPx(left, top, left + (int)Math.Round(element.ActualWidth * scale), top + (int)Math.Round(element.ActualHeight * scale));
    }

    public static string GlyphFor(ItemKind kind) => kind switch
    {
        ItemKind.Group => "\uE8F1",
        ItemKind.Executable => "\uE71D",
        ItemKind.Folder => "\uE8B7",
        ItemKind.File => "\uE8A5",
        ItemKind.Shortcut => "\uE71B",
        ItemKind.Url => "\uE774",
        ItemKind.Script => "\uE756",
        ItemKind.Rdp => "\uE7F4",
        _ => "\uE8A5",
    };

    public static FontIcon Glyph(string glyph, double size) => new()
    {
        Glyph = glyph, FontSize = size, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
    };

    public static Brush ThemeBrush(string key) => (Brush)Microsoft.UI.Xaml.Application.Current.Resources[key];

    public static WriteableBitmap ToBitmap(IconImage icon)
    {
        var bitmap = new WriteableBitmap(icon.Width, icon.Height);
        using (var stream = bitmap.PixelBuffer.AsStream())
        {
            stream.Write(icon.Bgra, 0, icon.Bgra.Length);
        }

        bitmap.Invalidate();
        return bitmap;
    }

    /// <summary>
    /// Renders a pin's icon into <paramref name="host"/>. An explicit <see cref="Pin.Icon"/> (Windows glyph, custom SVG
    /// or file icon at an index) overrides the window/shell icon; URLs load their favicon; otherwise the window icon
    /// (when running) or shell icon is loaded.
    /// </summary>
    public static void BindPinIcon(Panel host, IIconProvider icons, Pin pin, int sizeDip, double scale, nint window = 0)
    {
        if (TryRenderCustomIcon(host, pin.Icon, sizeDip)) return;
        if (pin.Icon is { Kind: PinIconKind.FileIcon, Key: { Length: > 0 } filePath } fileIcon)
        {
            BindLoadedIcon(host, GlyphFor(pin.Kind), sizeDip,
                () => icons.GetIconAtIndexAsync(filePath, fileIcon.Index ?? 0, RequestSizePx(sizeDip, scale), CancellationToken.None));
            return;
        }

        if (pin.IconPath is null && pin.Kind == ItemKind.Url && !string.IsNullOrWhiteSpace(pin.Target))
        {
            BindLoadedIcon(host, GlyphFor(pin.Kind), sizeDip,
                () => icons.GetFaviconAsync(pin.Target, RequestSizePx(sizeDip, scale), CancellationToken.None));
            return;
        }

        var path = pin.IconPath ?? (pin.Kind is ItemKind.Url or ItemKind.Group ? null : pin.Target);
        BindIcon(host, icons, path, window, GlyphFor(pin.Kind), sizeDip, scale);
    }

    /// <summary>Renders a workspace or Global dock icon, supporting glyph, SVG and file icons with fallback to the default glyph.</summary>
    public static void BindWorkspaceIcon(Panel host, IIconProvider icons, PinIcon? icon, string fallbackGlyph, int sizeDip, double scale, double fallbackGlyphScale = 0.55)
    {
        if (TryRenderCustomIcon(host, icon, sizeDip)) return;
        if (icon is { Kind: PinIconKind.FileIcon, Key: { Length: > 0 } filePath })
        {
            BindLoadedIcon(host, fallbackGlyph, sizeDip,
                () => icons.GetIconAtIndexAsync(filePath, icon.Index ?? 0, RequestSizePx(sizeDip, scale), CancellationToken.None),
                fallbackGlyphScale);
            return;
        }

        InvalidateEpoch(host);
        host.Children.Clear();
        host.Children.Add(Glyph(fallbackGlyph, sizeDip * fallbackGlyphScale));
    }

    private static int RequestSizePx(int sizeDip, double scale) => Math.Max(64, (int)Math.Ceiling(sizeDip * scale * 2));

    public static bool TryRenderCustomIcon(Panel host, PinIcon? icon, int sizeDip)
    {
        if (icon is null || icon.Kind == PinIconKind.Default) return false;
        if (icon.Kind == PinIconKind.WindowsGlyph && IconCatalog.GlyphString(icon.Key) is { } glyph)
        {
            InvalidateEpoch(host);
            host.Children.Clear();
            host.Children.Add(Glyph(glyph, sizeDip * 0.68));
            return true;
        }

        if (icon.Kind == PinIconKind.CustomSvg && IconCatalog.FindCustomSvg(icon.Key) is { } svg)
        {
            InvalidateEpoch(host);
            host.Children.Clear();
            host.Children.Add(RenderSvg(svg.Data, sizeDip, icon.PathColor, icon.BackgroundColor));
            return true;
        }

        return false;
    }

    public static UIElement RenderSvg(string pathData, int sizeDip, string? pathColor, string? backgroundColor)
    {
        var hasBg = TryParseColor(backgroundColor, out var bgColor);
        var pathBrush = TryParseColor(pathColor, out var fgColor)
            ? new SolidColorBrush(fgColor)
            : ThemeBrush("TextFillColorPrimaryBrush");

        // XamlReader parses standard SVG path syntax natively into a WinUI Path without external dependencies.
        var xaml = $"<Path xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Data=\"{System.Security.SecurityElement.Escape(pathData)}\" Stretch=\"Uniform\" />";
        var shape = (Microsoft.UI.Xaml.Shapes.Path)Microsoft.UI.Xaml.Markup.XamlReader.Load(xaml);
        shape.Fill = pathBrush;

        var box = new Viewbox
        {
            Child = shape,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var pad = hasBg ? Math.Max(2, sizeDip * 0.16) : Math.Max(1, sizeDip * 0.06);
        return new Border
        {
            Width = sizeDip,
            Height = sizeDip,
            CornerRadius = new CornerRadius(Math.Max(3, sizeDip * 0.22)),
            Background = hasBg ? new SolidColorBrush(bgColor) : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Padding = new Thickness(pad),
            Child = box,
        };
    }

    public static bool TryParseColor(string? hex, out global::Windows.UI.Color color)
    {
        color = default;
        if (!IconCatalog.IsValidHexColor(hex)) return false;
        var span = hex!.AsSpan(1);
        byte a = 255;
        var offset = 0;
        if (span.Length == 8)
        {
            a = byte.Parse(span[..2], System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
            offset = 2;
        }

        var r = byte.Parse(span.Slice(offset, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
        var g = byte.Parse(span.Slice(offset + 2, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
        var b = byte.Parse(span.Slice(offset + 4, 2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture);
        color = global::Windows.UI.Color.FromArgb(a, r, g, b);
        return true;
    }

    private static void InvalidateEpoch(Panel host) => IconEpochs.GetOrCreateValue(host).Value++;

    public static ElementTheme ThemeOf(ThemeSetting setting) => setting switch
    {
        ThemeSetting.Light => ElementTheme.Light,
        ThemeSetting.Dark => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    private static readonly ConditionalWeakTable<Panel, StrongBox<int>> IconEpochs = new();

    public static void BindIcon(Panel host, IIconProvider icons, string? path, string fallbackGlyph, int sizeDip, double scale) =>
        BindIcon(host, icons, path, 0, fallbackGlyph, sizeDip, scale);

    /// <summary>
    /// A cached icon completes before the panel is in a tree, so readiness cannot be judged from <c>XamlRoot</c>.
    /// The epoch drops a result that belongs to an earlier request for the same panel. Updates always marshal back via
    /// <see cref="DependencyObject.DispatcherQueue"/> because timer-driven renders do not always carry a SynchronizationContext.
    /// </summary>
    public static void BindIcon(Panel host, IIconProvider icons, string? path, nint window, string fallbackGlyph, int sizeDip, double scale)
    {
        if (path is null && window == 0)
        {
            InvalidateEpoch(host);
            host.Children.Clear();
            host.Children.Add(Glyph(fallbackGlyph, sizeDip * 0.62));
            return;
        }

        var px = RequestSizePx(sizeDip, scale);
        BindLoadedIcon(host, fallbackGlyph, sizeDip,
            () => window != 0
                ? icons.GetWindowIconAsync(window, path, px, CancellationToken.None)
                : icons.GetIconAsync(path!, px, CancellationToken.None));
    }

    private static async void BindLoadedIcon(Panel host, string fallbackGlyph, int sizeDip, Func<Task<IconImage?>> loader, double fallbackGlyphScale = 0.62)
    {
        var epoch = IconEpochs.GetOrCreateValue(host);
        var ticket = ++epoch.Value;
        // A newly created Panel in DockWindow.MakeCell is not in the visual tree yet, so host.DispatcherQueue can be null;
        // GetForCurrentThread() always returns the UI thread's queue.
        var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread() ?? host.DispatcherQueue;
        host.Children.Clear();
        host.Children.Add(Glyph(fallbackGlyph, sizeDip * fallbackGlyphScale));
        if (dispatcher is null) return;
        try
        {
            var icon = await loader().ConfigureAwait(false);
            if (icon is null) return;

            void Apply()
            {
                if (ticket != epoch.Value) return;
                try
                {
                    host.Children.Clear();
                    host.Children.Add(new Image { Source = ToBitmap(icon), Width = sizeDip, Height = sizeDip, Stretch = Stretch.Uniform });
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                    // Keep the glyph if the window is already closing.
                }
            }

            if (dispatcher.HasThreadAccess) Apply();
            else dispatcher.TryEnqueue(Apply);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TaskCanceledException or System.Runtime.InteropServices.COMException)
        {
            // Keep the glyph: an icon is decoration and must never fail a render.
        }
    }
}

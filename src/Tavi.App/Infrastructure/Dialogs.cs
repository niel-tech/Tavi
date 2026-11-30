using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tavi.Core;
using Tavi.Windows.Shell;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Tavi.App.Infrastructure;

/// <summary>Small modal helpers for Settings. Destructive operations always go through <see cref="ConfirmAsync"/>.</summary>
internal static class Dialogs
{
    public static async Task<bool> ConfirmAsync(XamlRoot root, string title, string body, string primary, bool destructive = false)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = title, Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = primary, CloseButtonText = Loc.Get("common.cancel"), DefaultButton = ContentDialogButton.Close,
        };
        if (destructive) dialog.PrimaryButtonStyle = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"];
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    /// <summary>Returns the trimmed text, or null when cancelled or empty.</summary>
    public static async Task<string?> AskTextAsync(XamlRoot root, string title, string header, string initial = "")
    {
        var box = new TextBox { Header = header, Text = initial, MaxLength = Limits.MaxTargetLength, MinWidth = 360 };
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = title, Content = box, PrimaryButtonText = Loc.Get("common.ok"),
            CloseButtonText = Loc.Get("common.cancel"), DefaultButton = ContentDialogButton.Primary,
        };
        var result = await dialog.ShowAsync();
        var text = box.Text.Trim();
        return result == ContentDialogResult.Primary && text.Length > 0 ? text : null;
    }

    public static async Task InfoAsync(XamlRoot root, string title, string body)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = root, Title = title, Content = new ScrollViewer { MaxHeight = 420, Content = new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } },
            CloseButtonText = Loc.Get("common.ok"),
        };
        await dialog.ShowAsync();
    }

    public static Task<string?> PickFileAsync(Window owner, params string[] extensions) =>
        Task.FromResult(ShellOpenFileDialog.Pick(WindowNative.GetWindowHandle(owner), extensions.DefaultIfEmpty("*").ToArray()));

    public static async Task<string?> PickFolderAsync(Window owner)
    {
        var picker = new FolderPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        picker.FileTypeFilter.Add("*");
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    public static async Task<string?> PickSavePathAsync(Window owner, string suggestedName, string extension, string description)
    {
        var picker = new FileSavePicker { SuggestedFileName = suggestedName };
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(owner));
        picker.FileTypeChoices.Add(description, [extension]);
        return (await picker.PickSaveFileAsync())?.Path;
    }
}

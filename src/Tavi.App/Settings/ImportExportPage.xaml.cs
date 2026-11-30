using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tavi.App.Infrastructure;
using Tavi.Application.Workspaces;
using Tavi.Core;
using Tavi.Core.Serialization;

namespace Tavi.App;

/// <summary>
/// Portable export and guarded import (docs/06). Import is a preview first; nothing from a file runs or is probed, and
/// executable-like entries arrive as "needs review". Replacing the configuration always backs the current file up first.
/// </summary>
internal sealed partial class ImportExportPage : UserControl, ISettingsPage
{
    private UiContext _ui = null!;
    private Window _owner = null!;
    private ImportPreview? _preview;

    public ImportExportPage() => InitializeComponent();

    public void Bind(UiContext ui, Window owner)
    {
        _ui = ui;
        _owner = owner;
        ApplyText();
    }

    public void ApplyText()
    {
        PageTitle.Text = Loc.Get("io.title");
        ExportHeader.Text = Loc.Get("io.export");
        ExportNote.Text = Loc.Get("io.exportNote");
        StripBindingsBox.Content = Loc.Get("io.stripBindings");
        StripHintsBox.Content = Loc.Get("io.stripHints");
        ExportButton.Content = Loc.Get("io.exportButton");
        ImportHeader.Text = Loc.Get("io.import");
        ImportNote.Text = Loc.Get("io.importNote");
        ChooseButton.Content = Loc.Get("io.choose");
        MergeOption.Content = Loc.Get("io.merge");
        ReplaceOption.Content = Loc.Get("io.replace");
        ApplyButton.Content = Loc.Get("io.apply");
        BackupHeader.Text = Loc.Get("io.backup");
        BackupButton.Content = Loc.Get("io.backupButton");
    }

    public void Refresh(AppState state)
    {
        var canSave = state.CanSave;
        ExportButton.IsEnabled = true;
        ChooseButton.IsEnabled = canSave;
        BackupButton.IsEnabled = canSave;
        ApplyButton.IsEnabled = canSave && _preview is { IsValid: true };
    }

    private async void OnExport(object sender, RoutedEventArgs e)
    {
        ResultBar.IsOpen = false;
        var options = new ExportOptions(StripBindingsBox.IsChecked == true, StripHintsBox.IsChecked == true);
        var package = ConfigPortability.Export(_ui.Coordinator.State.Config, options);
        var path = await Dialogs.PickSavePathAsync(_owner, "tavi-workspaces", ".json", Loc.Get("io.fileType"));
        if (path is null) return;
        try
        {
            await File.WriteAllTextAsync(path, package.Json, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorBar.Report(Result.Fail("exportFailed", ex.Message));
            return;
        }

        ErrorBar.IsOpen = false;
        ResultBar.Title = Loc.Get("io.exported");
        ResultBar.Message = "";
        ResultBar.Severity = InfoBarSeverity.Success;
        ResultBar.IsOpen = true;

        // The file is portable but may still carry personal paths or account hints; say exactly which entries.
        ExportReview.Text = package.ReviewItems.Count == 0
            ? ""
            : Loc.Get("io.reviewBeforeSharing") + "\r\n" + string.Join("\r\n", package.ReviewItems.Take(40).Select(i => $"- {i.Name}: {Loc.Get("io.reason." + i.Reason)} ({i.Detail})"))
              + (package.ReviewItems.Count > 40 ? "\r\n\u2026" : "");
    }

    private async void OnChoose(object sender, RoutedEventArgs e)
    {
        ResultBar.IsOpen = false;
        _preview = null;
        PreviewPanel.Visibility = Visibility.Collapsed;
        var path = await Dialogs.PickFileAsync(_owner, ".json");
        if (path is null) return;

        string json;
        try
        {
            if (new FileInfo(path).Length > Limits.MaxFileBytes)
            {
                ErrorBar.Report(Result.Fail("tooLarge", Loc.Get("io.tooLarge")));
                return;
            }

            json = await File.ReadAllTextAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorBar.Report(Result.Fail("readFailed", ex.Message));
            return;
        }

        ErrorBar.IsOpen = false;
        _preview = ConfigPortability.Preview(_ui.Coordinator.State.Config, json);
        ShowPreview(_preview);
        Refresh(_ui.Coordinator.State);
    }

    private void ShowPreview(ImportPreview preview)
    {
        PreviewPanel.Visibility = Visibility.Visible;
        var details = new StringBuilder();
        if (preview.ParseError is { } parse)
        {
            PreviewSummary.Text = Loc.Get("io.invalid");
            details.AppendLine(parse);
        }
        else
        {
            PreviewSummary.Text = preview.IsValid
                ? Loc.Format("io.previewOk", preview.EntryCount, preview.NeedsReviewCount)
                : Loc.Get("io.invalid");
            foreach (var issue in preview.Issues.Take(20)) details.AppendLine($"- {issue.Message}");
            foreach (var conflict in preview.Conflicts) details.AppendLine($"- {conflict.Description}");
            if (preview.IsValid && preview.NeedsReviewCount > 0) details.AppendLine(Loc.Get("io.reviewNote"));
        }

        PreviewDetails.Text = details.ToString().TrimEnd();
        StrategyBox.IsEnabled = preview.IsValid;
    }

    private async void OnApply(object sender, RoutedEventArgs e)
    {
        if (_preview is not { IsValid: true, Config: { } imported }) return;
        var replace = StrategyBox.SelectedIndex == 1;
        if (replace)
        {
            if (!await Dialogs.ConfirmAsync(XamlRoot, Loc.Get("io.replace"), Loc.Get("io.replaceBody"), Loc.Get("io.apply"), destructive: true)) return;
            // The previous file stays recoverable: back it up before it is replaced (docs/06).
            var backup = await _ui.Services.Store.BackupCurrentAsync(CancellationToken.None);
            if (!ErrorBar.Report(backup)) return;
        }

        var result = await _ui.Coordinator.UpdateConfigAsync(c => replace ? ConfigPortability.Replace(c, imported) : ConfigPortability.Merge(c, imported), CancellationToken.None);
        if (!ErrorBar.Report(result)) return;
        ResultBar.Title = Loc.Get("io.imported");
        ResultBar.Message = Loc.Format("io.importedReview", _preview.NeedsReviewCount);
        ResultBar.IsOpen = true;
        _preview = null;
        PreviewPanel.Visibility = Visibility.Collapsed;
    }

    private async void OnBackup(object sender, RoutedEventArgs e)
    {
        var result = await _ui.Services.Store.BackupCurrentAsync(CancellationToken.None);
        if (!ErrorBar.Report(result)) return;
        ResultBar.Title = Loc.Get("io.backedUp");
        ResultBar.Message = "";
        ResultBar.IsOpen = true;
    }
}

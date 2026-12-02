using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Tavi.App.Infrastructure;
using Tavi.Application.Workspaces;
using Tavi.Core;
using Tavi.Core.Model;

namespace Tavi.App;

/// <summary>Dock appearance and mode. Changes apply immediately; the dock host re-lays out from the saved settings.</summary>
internal sealed partial class DockPage : UserControl, ISettingsPage
{
    private UiContext? _ui;
    private readonly DispatcherQueueTimer _debounce;
    // Starts true: XAML sets slider ranges and values during InitializeComponent, which fires ValueChanged before Bind.
    private bool _updating = true;

    public DockPage()
    {
        InitializeComponent();
        // Sliders fire for every step while dragged; one save after the user pauses keeps the file and the dock calm.
        _debounce = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _debounce.Interval = TimeSpan.FromMilliseconds(350);
        _debounce.IsRepeating = false;
        _debounce.Tick += async (_, _) => await CommitSlidersAsync();
        _updating = false;
    }

    public void Bind(UiContext ui, Window owner)
    {
        _ui = ui;
        ApplyText();
    }

    public void ApplyText()
    {
        PageTitle.Text = Loc.Get("dock.title");
        ModeBox.Header = Loc.Get("dock.mode");
        SupplementaryOption.Content = Loc.Get("dock.mode.supplementary");
        TaskbarHiddenOption.Content = Loc.Get("dock.mode.taskbarHidden");
        SizeSlider.Header = Loc.Get("dock.iconSize");
        GapSlider.Header = Loc.Get("dock.bottomGap");
        ThemeBox.Header = Loc.Get("dock.theme");
        LanguageBox.Header = Loc.Get("dock.language");
        ReserveSwitch.Header = Loc.Get("dock.reserve");
        ReserveSwitch.OnContent = ReserveSwitch.OffContent = "";
        ReserveNote.Text = Loc.Get("dock.reserveNote");
        HotkeyNote.Text = Loc.Get("dock.hotkeys");

        _updating = true;
        ThemeBox.Items.Clear();
        foreach (var theme in Enum.GetValues<ThemeSetting>()) ThemeBox.Items.Add(new ComboBoxItem { Content = Loc.Get("theme." + theme), Tag = theme });
        LanguageBox.Items.Clear();
        foreach (var lang in new[] { "system", "en", "de" }) LanguageBox.Items.Add(new ComboBoxItem { Content = Loc.Get("language." + lang), Tag = lang });
        _updating = false;
        if (_ui is not null) Refresh(_ui.Coordinator.State);
    }

    public void Refresh(AppState state)
    {
        if (_ui is null) return;
        _updating = true;
        try
        {
            var dock = state.Config.Dock;
            var canSave = state.CanSave;
            ModeBox.SelectedIndex = ModeIndex(dock.Mode);
            // Offered only where the dock has checked the taskbar mode; the reason is in Diagnostics and the status line.
            TaskbarHiddenOption.IsEnabled = canSave && _ui.Services.Dock.Capabilities.TaskbarHidden.IsUsable;
            SizeSlider.Value = Math.Clamp(dock.IconSizeDip, (int)SizeSlider.Minimum, (int)SizeSlider.Maximum);
            GapSlider.Value = dock.BottomGapDip;
            ThemeBox.SelectedItem = ThemeBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (ThemeSetting)i.Tag == dock.Theme);
            LanguageBox.SelectedItem = LanguageBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == state.Config.Language);
            foreach (Control c in new Control[] { ModeBox, SizeSlider, GapSlider, ThemeBox, LanguageBox }) c.IsEnabled = canSave;

            var status = _ui.Services.Dock.Status;
            ModeStatus.Text = status.FallbackReason is not null
                ? Loc.Get("dock.fallback")
                : Loc.Format("dock.effective", Loc.Get("dock.mode." + ModeKey(status.EffectiveMode)));
            SizeSlider.Header = Loc.Format("dock.iconSizeValue", dock.IconSizeDip);
            GapSlider.Header = Loc.Format("dock.bottomGapValue", dock.BottomGapDip);
        }
        finally
        {
            _updating = false;
        }
    }

    private async Task CommitAsync(Func<TaviConfig, TaviConfig> edit)
    {
        if (_ui is null) return;
        ErrorBar.Report(await _ui.Coordinator.UpdateConfigAsync(c => Result<TaviConfig>.Ok(edit(c)), CancellationToken.None));
    }

    private async void OnModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _ui is null) return;
        var mode = ModeBox.SelectedIndex == 1 ? DockMode.TaskbarHidden : DockMode.Supplementary;
        await CommitAsync(c => c with { Dock = c.Dock.WithMode(mode) });
    }

    // Radio order follows the user-facing names: 0 Ergänzend, 1 Primär (taskbar hidden).
    private static int ModeIndex(DockMode mode) => mode == DockMode.TaskbarHidden ? 1 : 0;

    private static string ModeKey(DockMode mode) => mode switch
    {
        DockMode.TaskbarHidden => "taskbarHidden",
        _ => "supplementary",
    };

    private void OnSliderChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_updating || _ui is null) return;
        SizeSlider.Header = Loc.Format("dock.iconSizeValue", (int)SizeSlider.Value);
        GapSlider.Header = Loc.Format("dock.bottomGapValue", (int)GapSlider.Value);
        _debounce.Stop();
        _debounce.Start();
    }

    private Task CommitSlidersAsync()
    {
        int size = (int)SizeSlider.Value, gap = (int)GapSlider.Value;
        return CommitAsync(c => c with { Dock = c.Dock with { IconSizeDip = size, BottomGapDip = gap } });
    }

    private async void OnThemeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _ui is null || ThemeBox.SelectedItem is not ComboBoxItem { Tag: ThemeSetting theme }) return;
        await CommitAsync(c => c with { Dock = c.Dock with { Theme = theme } });
    }

    private async void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updating || _ui is null || LanguageBox.SelectedItem is not ComboBoxItem { Tag: string language }) return;
        await CommitAsync(c => c with { Language = language });
    }
}

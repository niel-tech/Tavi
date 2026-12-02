using Tavi.Application.Configuration;
using Tavi.Application.Ports;
using Tavi.Application.Workspaces;
using Tavi.Core.Model;
using Tavi.Core.Serialization;

namespace Tavi.Application.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tavi-tests-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public class StoreTests
{
    [Fact]
    public async Task Missing_file_yields_a_usable_default_and_writes_nothing()
    {
        using var dir = new TempDir();
        using var store = new JsonConfigurationStore(dir.Path);

        var loaded = await store.LoadAsync(default);

        Assert.Equal(ConfigLoadStatus.CreatedDefault, loaded.Status);
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public async Task Save_then_load_roundtrips_and_second_save_keeps_the_previous_file_as_backup()
    {
        using var dir = new TempDir();
        using (var store = new JsonConfigurationStore(dir.Path))
        {
            await store.LoadAsync(default);
            Assert.True((await store.SaveAsync(T.Config(global: [T.Exe("one")]), default)).Success);
            Assert.True((await store.SaveAsync(T.Config(global: [T.Exe("two")]), default)).Success);
        }

        using var again = new JsonConfigurationStore(dir.Path);
        var loaded = await again.LoadAsync(default);
        var backup = ConfigSerializer.Deserialize(await File.ReadAllBytesAsync(again.FilePath + ".bak"));

        Assert.Equal(ConfigLoadStatus.Loaded, loaded.Status);
        Assert.Equal("two", loaded.Config.GlobalPins[0].Name);
        Assert.Equal("one", backup.Value!.GlobalPins[0].Name);
        Assert.True(loaded.BackupAvailable);
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp-*"));
    }

    [Fact]
    public async Task Invalid_config_is_never_written()
    {
        using var dir = new TempDir();
        using var store = new JsonConfigurationStore(dir.Path);
        await store.LoadAsync(default);

        var bad = T.Config(global: [T.Exe("x", target: "")]);
        var result = await store.SaveAsync(bad, default);

        Assert.Equal("invalid", result.Error!.Code);
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public async Task Cancelled_save_leaves_the_live_file_untouched_and_no_temp_file()
    {
        using var dir = new TempDir();
        using var store = new JsonConfigurationStore(dir.Path);
        await store.LoadAsync(default);
        await store.SaveAsync(T.Config(global: [T.Exe("keep")]), default);
        var before = await File.ReadAllBytesAsync(store.FilePath);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(T.Config(global: [T.Exe("lose")]), cts.Token));

        Assert.Equal(before, await File.ReadAllBytesAsync(store.FilePath));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp-*"));
    }

    [Fact]
    public async Task Stale_temp_file_from_an_interrupted_write_is_ignored_and_removed()
    {
        using var dir = new TempDir();
        using (var store = new JsonConfigurationStore(dir.Path))
        {
            await store.LoadAsync(default);
            await store.SaveAsync(T.Config(global: [T.Exe("good")]), default);
        }

        await File.WriteAllTextAsync(Path.Combine(dir.Path, "settings.json.tmp-deadbeef"), "{ half written");
        using var again = new JsonConfigurationStore(dir.Path);
        var loaded = await again.LoadAsync(default);

        Assert.Equal(ConfigLoadStatus.Loaded, loaded.Status);
        Assert.Equal("good", loaded.Config.GlobalPins[0].Name);
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp-*"));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"schemaVersion\": 99}")]
    [InlineData("{\"schemaVersion\": 1, \"surprise\": true}")]
    public async Task Unusable_file_needs_recovery_blocks_saving_and_is_not_overwritten(string content)
    {
        using var dir = new TempDir();
        using (var seed = new JsonConfigurationStore(dir.Path))
        {
            await seed.LoadAsync(default);
            await seed.SaveAsync(T.Config(global: [T.Exe("a")]), default);
            await seed.SaveAsync(T.Config(global: [T.Exe("b")]), default);
        }

        await File.WriteAllTextAsync(Path.Combine(dir.Path, "settings.json"), content);
        using var store = new JsonConfigurationStore(dir.Path);
        var loaded = await store.LoadAsync(default);
        var save = await store.SaveAsync(T.Config(), default);

        Assert.Equal(ConfigLoadStatus.NeedsRecovery, loaded.Status);
        Assert.True(loaded.BackupAvailable);
        Assert.Equal("recoveryPending", save.Error!.Code);
        Assert.Equal(content, await File.ReadAllTextAsync(store.FilePath));
    }

    [Fact]
    public async Task Recovery_from_backup_restores_the_last_good_file_and_keeps_the_corrupt_one()
    {
        using var dir = new TempDir();
        using (var seed = new JsonConfigurationStore(dir.Path))
        {
            await seed.LoadAsync(default);
            await seed.SaveAsync(T.Config(global: [T.Exe("a")]), default);
            await seed.SaveAsync(T.Config(global: [T.Exe("b")]), default);
        }

        await File.WriteAllTextAsync(Path.Combine(dir.Path, "settings.json"), "garbage");
        using var store = new JsonConfigurationStore(dir.Path);
        await store.LoadAsync(default);

        var recovered = await store.RecoverFromBackupAsync(default);

        Assert.True(recovered.Success);
        Assert.Equal("a", recovered.Value!.GlobalPins[0].Name);
        Assert.Single(Directory.GetFiles(dir.Path, "settings.json.corrupt-*"));
        Assert.True((await store.SaveAsync(recovered.Value, default)).Success);
    }

    [Fact]
    public async Task Starting_empty_preserves_the_corrupt_file_under_a_new_name()
    {
        using var dir = new TempDir();
        await File.WriteAllTextAsync(Path.Combine(dir.Path, "settings.json"), "garbage");
        using var store = new JsonConfigurationStore(dir.Path);
        Assert.Equal(ConfigLoadStatus.NeedsRecovery, (await store.LoadAsync(default)).Status);

        var empty = await store.StartEmptyKeepingCorruptFileAsync(default);

        Assert.True(empty.Success);
        Assert.Equal("garbage", await File.ReadAllTextAsync(Directory.GetFiles(dir.Path, "settings.json.corrupt-*").Single()));
        Assert.True((await store.SaveAsync(empty.Value!, default)).Success);
    }

    [Fact]
    public async Task Oversized_file_needs_recovery_instead_of_being_parsed()
    {
        using var dir = new TempDir();
        await using (var f = File.Create(Path.Combine(dir.Path, "settings.json"))) f.SetLength(5 * 1024 * 1024);
        using var store = new JsonConfigurationStore(dir.Path);

        Assert.Equal(ConfigLoadStatus.NeedsRecovery, (await store.LoadAsync(default)).Status);
    }

    [Fact]
    public async Task Second_instance_is_read_only_and_cannot_write_or_clean_up()
    {
        using var dir = new TempDir();
        using var first = new JsonConfigurationStore(dir.Path);
        await first.LoadAsync(default);
        await first.SaveAsync(T.Config(global: [T.Exe("a")]), default);
        await File.WriteAllTextAsync(Path.Combine(dir.Path, "settings.json.tmp-inflight"), "x");

        using var second = new JsonConfigurationStore(dir.Path);
        var loaded = await second.LoadAsync(default);
        var save = await second.SaveAsync(T.Config(), default);

        Assert.Equal(ConfigLoadStatus.ReadOnly, loaded.Status);
        Assert.Equal("a", loaded.Config.GlobalPins[0].Name);
        Assert.Equal("readOnly", save.Error!.Code);
        Assert.True(File.Exists(Path.Combine(dir.Path, "settings.json.tmp-inflight")));
    }

    [Fact]
    public async Task Saved_file_has_no_field_that_could_hold_a_secret()
    {
        using var dir = new TempDir();
        using var store = new JsonConfigurationStore(dir.Path);
        await store.LoadAsync(default);
        await store.SaveAsync(T.Config(global: [T.Exe("x", mode: LaunchMode.OtherUser) with { UsernameHint = @"CORP\alice" }]), default);

        var text = await File.ReadAllTextAsync(store.FilePath);

        Assert.DoesNotContain("password", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CORP", text);
    }
}

public class DockProjectorTests
{
    private static TrackedWindow Win(int hwnd, string? image, Guid? desktop, string title = "w", string? folderPath = null) =>
        new(hwnd, hwnd, 1, image, title, desktop, false, true, false, folderPath);

    private static AppState State(TaviConfig config, Guid current, Guid? active = null) => new()
    {
        Config = config,
        Desktops = new DesktopSnapshot([new DesktopInfo(current, "d", 0)], current),
        ActiveWorkspaceId = active,
    };

    [Fact]
    public void Running_indicator_requires_exact_full_path_match_on_the_current_desktop()
    {
        var current = Guid.NewGuid();
        var other = Guid.NewGuid();
        Pin match = T.Exe("match", @"C:\Tools\a.exe"), relative = T.Exe("rel", "a.exe"), wrongDesktop = T.Exe("far", @"C:\Tools\b.exe");
        var state = State(T.Config(global: [match, relative, wrongDesktop]), current);

        var model = DockProjector.Project(state, [Win(1, @"c:\tools\A.EXE", current), Win(2, @"C:\Tools\b.exe", other)], DockMode.Supplementary, "Global", "Settings");

        var byName = model.Items.Where(i => i.Pin is not null).ToDictionary(i => i.Pin!.Name);
        Assert.True(byName["match"].IsRunning);
        Assert.False(byName["rel"].IsRunning);
        Assert.False(byName["far"].IsRunning);
    }

    [Fact]
    public void Group_is_running_when_any_child_is_and_non_executables_never_claim_running()
    {
        var current = Guid.NewGuid();
        var folder = new Pin { Id = Guid.NewGuid(), Kind = ItemKind.Folder, Name = "f", Target = @"C:\Windows" };
        var group = T.Group("g", T.Exe("c", @"C:\Tools\a.exe"), folder);
        var state = State(T.Config(global: [group, folder with { Id = Guid.NewGuid() }]), current);

        var model = DockProjector.Project(state, [Win(1, @"C:\Tools\a.exe", current), Win(2, @"C:\Windows\explorer.exe", current)], DockMode.Supplementary, "G", "S");

        Assert.True(model.Items.Single(i => i.Kind == DockItemKind.Group).IsRunning);
        Assert.False(model.Items.Single(i => i.Pin?.Kind == ItemKind.Folder).IsRunning);
    }

    [Fact]
    public void Taskbar_hidden_mode_puts_the_taskbar_toggle_first_and_one_button_for_every_open_window()
    {
        var current = Guid.NewGuid();
        var state = State(T.Config(global: [T.Exe("pinned", @"C:\Tools\a.exe")]), current);
        TrackedWindow[] windows = [Win(2, @"C:\X\n.exe", current)];

        var hidden = DockProjector.Project(state, windows, DockMode.TaskbarHidden, "G", "S", "T");
        Assert.Equal(DockItemKind.TaskbarToggle, hidden.Items[0].Kind);
        Assert.Equal("T", hidden.Items[0].Label);
        Assert.Equal(DockItemKind.Separator, hidden.Items[1].Kind);
        Assert.Equal(DockItemKind.WorkspaceShortcut, hidden.Items[2].Kind);
        Assert.Equal(DockProjector.GlobalShortcutId, hidden.Items[2].WorkspaceId);
        Assert.Equal(1, hidden.Items.Count(i => i.Kind == DockItemKind.TaskbarToggle));
        Assert.Equal(DockItemKind.Running, hidden.Items[^2].Kind);
        Assert.Equal(DockItemKind.Settings, hidden.Items[^1].Kind);

        var supplementary = DockProjector.Project(state, windows, DockMode.Supplementary, "G", "S");
        Assert.DoesNotContain(supplementary.Items, i => i.Kind == DockItemKind.TaskbarToggle);
    }

    [Fact]
    public void Taskbar_hidden_mode_puts_every_open_window_in_one_button_supplementary_does_not()
    {
        var current = Guid.NewGuid();
        var state = State(T.Config(global: [T.Exe("pinned", @"C:\Tools\a.exe")]), current);
        TrackedWindow[] windows = [Win(1, @"C:\Tools\a.exe", current), Win(2, @"C:\X\n.exe", current), Win(3, @"C:\Y\other.exe", current)];

        var hidden = DockProjector.Project(state, windows, DockMode.TaskbarHidden, "G", "S");
        var supplementary = DockProjector.Project(state, windows, DockMode.Supplementary, "G", "S");

        var running = hidden.Items.Single(i => i.Kind == DockItemKind.Running);
        Assert.Equal([(nint)1, (nint)2, (nint)3], running.Windows);
        Assert.Equal(DockItemKind.Settings, hidden.Items[^1].Kind);
        Assert.Equal(running, hidden.Items[^2]);
        Assert.True(hidden.Items.Single(i => i.Pin?.Name == "pinned").IsRunning);
        Assert.DoesNotContain(supplementary.Items, i => i.Kind == DockItemKind.Running);
    }

    [Fact]
    public void Global_and_workspace_pins_are_separated_and_content_counts_match()
    {
        var current = Guid.NewGuid();
        var ws = T.Ws("W", current, false, T.Exe("w1"));
        var state = State(T.Config([ws], [T.Exe("g1"), T.Exe("g2")]), current, ws.Id);

        var model = DockProjector.Project(state, [], DockMode.Supplementary, "Global", "Settings");

        Assert.Equal(DockItemKind.WorkspaceShortcut, model.Items[0].Kind);
        Assert.Equal("Global", model.Items[0].Label);
        Assert.Equal(3, model.Content.SeparatorCount);
        Assert.Equal(model.Items.Count - 3, model.Content.ItemCount);
        Assert.Equal(DockItemKind.Separator, model.Items[^2].Kind);
        Assert.Equal("sep-settings", model.Items[^2].Key);
        Assert.Equal(DockItemKind.Settings, model.Items[^1].Kind);
    }

    [Fact]
    public void Without_an_active_workspace_global_is_active_and_no_workspace_pins_are_shown()
    {
        var current = Guid.NewGuid();
        var ws = T.Ws("W", Guid.NewGuid(), false, T.Exe("hidden"));
        var model = DockProjector.Project(State(T.Config([ws], [T.Exe("g")]), current), [], DockMode.Supplementary, "Global", "S");

        Assert.Equal("Global", model.Items[0].Label);
        Assert.True(model.Items[0].IsRunning);
        Assert.DoesNotContain(model.Items, i => i.Pin?.Name == "hidden");
    }

    [Fact]
    public void Workspace_shortcuts_show_global_by_default_and_keep_the_chosen_order_before_programs()
    {
        var current = Guid.NewGuid();
        var first = T.Ws("First", current);
        var second = T.Ws("Second");
        var config = T.Config([second, first], [T.Exe("g")]) with
        {
            Dock = new DockSettings { WorkspaceShortcuts = [second.Id, Guid.NewGuid(), first.Id] },
        };

        var model = DockProjector.Project(State(config, current, first.Id), [], DockMode.Supplementary, "Global", "Settings");

        Assert.Equal(["Global", "Second", "First"], model.Items.Where(i => i.Kind == DockItemKind.WorkspaceShortcut).Select(i => i.Label));
        Assert.Equal(first.Id, model.Items.Single(i => i.Kind == DockItemKind.WorkspaceShortcut && i.IsRunning).WorkspaceId);
        var separator = model.Items.Select((item, index) => (item, index)).Single(x => x.item.Key == "sep-workspaces").index;
        var pin = model.Items.Select((item, index) => (item, index)).Single(x => x.item.Pin?.Name == "g").index;
        Assert.True(separator < pin);
        Assert.Equal(DockItemKind.Settings, model.Items[^1].Kind);
    }

    [Fact]
    public void Global_keeps_its_place_in_the_shortcut_order()
    {
        var current = Guid.NewGuid();
        var first = T.Ws("First", current);
        var config = T.Config([first], [T.Exe("g")]) with
        {
            Dock = new DockSettings { WorkspaceShortcuts = [DockProjector.GlobalShortcutId, first.Id] },
        };

        var model = DockProjector.Project(State(config, current, first.Id), [], DockMode.Supplementary, "Global", "Settings");
        var shortcuts = model.Items.Where(i => i.Kind == DockItemKind.WorkspaceShortcut).ToList();

        Assert.Equal(["Global", "First"], shortcuts.Select(i => i.Label));
        Assert.Equal(DockProjector.GlobalShortcutId, shortcuts[0].WorkspaceId);
        Assert.False(shortcuts[0].IsRunning);
        Assert.True(shortcuts[1].IsRunning);
    }

    [Fact]
    public void Dock_items_carry_their_separator_bounded_section()
    {
        var current = Guid.NewGuid();
        var ws = T.Ws("Work", current, false, T.Exe("w"));
        var config = T.Config([ws], [T.Exe("g")]) with
        {
            Dock = new DockSettings { WorkspaceShortcuts = [DockProjector.GlobalShortcutId, ws.Id] },
        };

        var model = DockProjector.Project(State(config, current, ws.Id), [], DockMode.Supplementary, "Global", "Settings");

        Assert.Equal(DockSection.WorkspaceShortcuts, model.Items[0].Section);
        Assert.All(model.Items.Where(i => i.Kind == DockItemKind.WorkspaceShortcut), i => Assert.Equal(DockSection.WorkspaceShortcuts, i.Section));
        Assert.All(model.Items.Where(i => i.Kind == DockItemKind.Separator), i => Assert.Equal(DockSection.None, i.Section));
        Assert.Equal(DockSection.GlobalPins, model.Items.Single(i => i.Pin?.Name == "g").Section);
        Assert.Equal(DockSection.WorkspacePins, model.Items.Single(i => i.Pin?.Name == "w").Section);
        Assert.Equal(DockSection.None, model.Items[^1].Section);
    }

    [Fact]
    public void Pinned_folders_match_exact_and_subfolder_paths_for_local_and_unc_and_exclude_divergent_paths()
    {
        var current = Guid.NewGuid();
        var localPin = new Pin { Id = Guid.NewGuid(), Kind = ItemKind.Folder, Name = "Work", Target = @"C:\Work" };
        var uncPin = new Pin { Id = Guid.NewGuid(), Kind = ItemKind.Folder, Name = "Nico", Target = @"\\bachema.intra\filedata\Transfer\Nico" };
        var state = State(T.Config(global: [localPin, uncPin]), current);

        TrackedWindow[] windows =
        [
            Win(1, @"C:\Windows\explorer.exe", current, "Work", @"C:\Work"),
            Win(2, @"C:\Windows\explorer.exe", current, "Sub", @"C:\Work\Sub\Deep"),
            Win(3, @"C:\Windows\explorer.exe", current, "Work2", @"C:\Work2"),
            Win(4, @"C:\Windows\explorer.exe", current, "Nico", @"\\BACHEMA.INTRA\filedata\Transfer\Nico\2026"),
            Win(5, @"C:\Windows\explorer.exe", current, "Transfer", @"\\bachema.intra\filedata\Transfer"),
        ];

        var model = DockProjector.Project(state, windows, DockMode.TaskbarHidden, "Global", "Settings");

        var workItem = model.Items.Single(i => i.Pin?.Id == localPin.Id);
        Assert.True(workItem.IsRunning);
        Assert.Equal([(nint)1, (nint)2], workItem.Windows);

        var uncItem = model.Items.Single(i => i.Pin?.Id == uncPin.Id);
        Assert.True(uncItem.IsRunning);
        Assert.Equal([(nint)4], uncItem.Windows);

        // The pins keep only their own windows. The button beside Settings lists every open window, including the divergent ones.
        var open = model.Items.Single(i => i.Kind == DockItemKind.Running);
        Assert.Equal([(nint)1, (nint)2, (nint)3, (nint)4, (nint)5], open.Windows);
        Assert.Equal(DockItemKind.Settings, model.Items[^1].Kind);
        Assert.Equal(open, model.Items[^2]);
    }

    [Fact]
    public void Nested_folder_pins_assign_an_explorer_window_to_the_most_specific_base_path()
    {
        var current = Guid.NewGuid();
        var parentPin = new Pin { Id = Guid.NewGuid(), Kind = ItemKind.Folder, Name = "Share", Target = @"\\server\share" };
        var childPin = new Pin { Id = Guid.NewGuid(), Kind = ItemKind.Folder, Name = "Sub", Target = @"\\server\share\sub" };
        var state = State(T.Config(global: [parentPin, childPin]), current);

        TrackedWindow[] windows =
        [
            Win(1, @"C:\Windows\explorer.exe", current, "Deep", @"\\server\share\sub\deep"),
            Win(2, @"C:\Windows\explorer.exe", current, "Other", @"\\server\share\other"),
        ];

        var model = DockProjector.Project(state, windows, DockMode.TaskbarHidden, "Global", "Settings");

        Assert.Equal([(nint)2], model.Items.Single(i => i.Pin?.Id == parentPin.Id).Windows);
        Assert.Equal([(nint)1], model.Items.Single(i => i.Pin?.Id == childPin.Id).Windows);
        Assert.Equal([(nint)1, (nint)2], model.Items.Single(i => i.Kind == DockItemKind.Running).Windows);
    }

    [Fact]
    public void Settings_always_has_a_single_vertical_separator_before_it()
    {
        var current = Guid.NewGuid();
        var empty = DockProjector.Project(State(T.Config(), current), [], DockMode.Supplementary, "Global", "Settings");
        // Only Global + sep-workspaces + Settings: no duplicate separator before Settings.
        Assert.Equal(DockItemKind.Separator, empty.Items[^2].Kind);
        Assert.Equal(1, empty.Content.SeparatorCount);

        var withPin = DockProjector.Project(State(T.Config(global: [T.Exe("a")]), current), [], DockMode.Supplementary, "Global", "Settings");
        Assert.Equal(DockItemKind.Separator, withPin.Items[^2].Kind);
        Assert.Equal("sep-settings", withPin.Items[^2].Key);
    }

    [Fact]
    public void Workspace_and_global_custom_icons_are_projected_and_validated()
    {
        var wsIcon = new PinIcon(PinIconKind.WindowsGlyph, "E8F1");
        var globalIcon = new PinIcon(PinIconKind.CustomSvg, "globe", "#FFFFFF", "#0078D4");
        var ws = new Workspace { Id = Guid.NewGuid(), Name = "Work", Icon = wsIcon };
        var cfg = new TaviConfig
        {
            Dock = new DockSettings { WorkspaceShortcuts = [ws.Id], GlobalIcon = globalIcon },
            Workspaces = [ws],
        };

        Assert.True(Tavi.Core.Validation.ConfigValidator.Validate(cfg).IsValid);

        var model = DockProjector.Project(State(cfg, Guid.NewGuid()), [], DockMode.Supplementary, "Global", "Settings");
        Assert.Equal(globalIcon, model.Items.Single(i => i.WorkspaceId == DockProjector.GlobalShortcutId).Icon);
        Assert.Equal(wsIcon, model.Items.Single(i => i.WorkspaceId == ws.Id).Icon);

        var invalid = cfg with { Workspaces = [ws with { Icon = new PinIcon(PinIconKind.WindowsGlyph, "not-a-glyph") }] };
        Assert.False(Tavi.Core.Validation.ConfigValidator.Validate(invalid).IsValid);

        var fileIcon = new PinIcon(PinIconKind.FileIcon, @"C:\Windows\System32\shell32.dll", Index: 3);
        var withFileIcon = cfg with { Workspaces = [ws with { Icon = fileIcon }] };
        Assert.True(Tavi.Core.Validation.ConfigValidator.Validate(withFileIcon).IsValid);

        var invalidFileIcon = cfg with { Workspaces = [ws with { Icon = new PinIcon(PinIconKind.FileIcon, "relative.exe", Index: -1) }] };
        Assert.False(Tavi.Core.Validation.ConfigValidator.Validate(invalidFileIcon).IsValid);
    }
}

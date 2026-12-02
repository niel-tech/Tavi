using System.Text;
using Tavi.Core.Model;
using Tavi.Core.Serialization;
using Tavi.Core.Tree;
using Tavi.Core.Validation;

namespace Tavi.Core.Tests;

public class SerializationAndPortabilityTests
{
    [Fact]
    public void Synthetic_example_file_is_valid_and_round_trips()
    {
        var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "settings.example.json"), Encoding.UTF8);
        var parsed = ConfigSerializer.Deserialize(json);
        Assert.True(parsed.Success, parsed.Error?.Message);
        Assert.True(ConfigValidator.Validate(parsed.Value!).IsValid);
        var again = ConfigSerializer.Deserialize(ConfigSerializer.Serialize(parsed.Value!));
        Assert.Equal(ConfigSerializer.Serialize(parsed.Value!), ConfigSerializer.Serialize(again.Value!));
    }

    [Fact]
    public void Unicode_and_unc_survive_a_round_trip_and_serialization_is_deterministic()
    {
        var pin = TestData.Exe("Prüfung 日本 😀", @"\\srv\share\Ünï\App.exe") with { Arguments = ["a b", "\"q\"", @"x\"] };
        var config = TestData.Config([pin]);
        var json = ConfigSerializer.Serialize(config);
        var back = ConfigSerializer.Deserialize(json).Value!;
        Assert.Equal(pin.Name, back.GlobalPins[0].Name);
        Assert.Equal(pin.Target, back.GlobalPins[0].Target);
        Assert.Equal(pin.Arguments, back.GlobalPins[0].Arguments);
        Assert.Equal(json, ConfigSerializer.Serialize(back));
    }

    [Fact]
    public void Enums_are_written_as_camel_case_strings()
    {
        var json = ConfigSerializer.Serialize(TestData.Config([TestData.Exe(mode: LaunchMode.NetworkOnly)]));
        Assert.Contains("\"launchMode\": \"networkOnly\"", json);
        Assert.Contains("\"mode\": \"supplementary\"", json);
    }

    [Fact]
    public void Stored_secondary_mode_loads_as_supplementary_and_never_as_taskbar_hidden()
    {
        var json = "{ \"schemaVersion\": 2, \"dock\": { \"mode\": \"primary\" } }";
        var config = ConfigSerializer.Deserialize(json);
        Assert.True(config.Success, config.Error?.Message);
        Assert.Equal(DockMode.Supplementary, config.Value!.Dock.Mode);
    }

    [Theory]
    [InlineData("{ \"schemaVersion\": 3 }", "unsupportedSchema")]
    [InlineData("{ \"dock\": {} }", "corrupt")]
    [InlineData("not json", "corrupt")]
    [InlineData("[]", "corrupt")]
    [InlineData("{ \"schemaVersion\": 1, \"unknown\": true }", "corrupt")]
    [InlineData("{ \"schemaVersion\": 1, \"dock\": { \"mode\": \"banana\" } }", "corrupt")]
    [InlineData("{ \"schemaVersion\": 1, \"dock\": { \"mode\": 1 } }", "corrupt")]
    public void Invalid_documents_are_rejected_with_a_typed_error(string json, string code)
    {
        var result = ConfigSerializer.Deserialize(json);
        Assert.False(result.Success);
        Assert.Equal(code, result.Error!.Code);
    }

    [Fact]
    public void Schema_1_files_lose_the_removed_reuse_policy_and_load_as_the_current_schema()
    {
        var current = ConfigSerializer.Serialize(TestData.Config([TestData.Exe("App")]));
        var v1 = current
            .Replace("\"schemaVersion\": 2", "\"schemaVersion\": 1")
            .Replace("\"reviewState\"", "\"reusePolicy\": \"reuseIfMatched\", \"reviewState\"");
        Assert.Contains("\"reusePolicy\"", v1);

        var result = ConfigSerializer.Deserialize(v1);

        Assert.True(result.Success, result.Error?.Message);
        Assert.Equal(TaviConfig.CurrentSchemaVersion, result.Value!.SchemaVersion);
        Assert.DoesNotContain("reusePolicy", ConfigSerializer.Serialize(result.Value));
    }

    [Fact]
    public void Current_schema_still_refuses_reuse_policy_as_an_unknown_member()
    {
        var current = ConfigSerializer.Serialize(TestData.Config([TestData.Exe("App")]));
        var json = current.Replace("\"reviewState\"", "\"reusePolicy\": \"reuseIfMatched\", \"reviewState\"");

        Assert.Equal("corrupt", ConfigSerializer.Deserialize(json).Error!.Code);
    }

    [Fact]
    public void Unsupported_schema_message_gives_a_recovery_instruction() =>
        Assert.Contains("restore a backup", ConfigSerializer.Deserialize("{ \"schemaVersion\": 9 }").Error!.Message, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Files_over_four_mib_are_refused()
    {
        var result = ConfigSerializer.Deserialize(new byte[(4 * 1024 * 1024) + 1]);
        Assert.Equal("tooLarge", result.Error!.Code);
    }

    [Fact]
    public void Export_strips_bindings_and_lists_what_needs_review()
    {
        var local = TestData.Exe("local", @"C:\Users\someone\a.exe");
        var unc = TestData.Exe("unc", @"\\srv\share\b.exe", LaunchMode.OtherUser) with { UsernameHint = @"EX\me" };
        var ws = TestData.Workspace("w", local, unc) with { NativeDesktopId = Guid.NewGuid() };
        var package = ConfigPortability.Export(TestData.Config(null, ws));
        var parsed = ConfigSerializer.Deserialize(package.Json).Value!;
        Assert.Null(parsed.Workspaces[0].NativeDesktopId);
        Assert.Contains(package.ReviewItems, r => r.Reason == "localPath" && r.PinId == local.Id);
        Assert.Contains(package.ReviewItems, r => r.Reason == "usernameHint" && r.Detail == @"EX\me");
        Assert.DoesNotContain(package.ReviewItems, r => r.PinId == unc.Id && r.Reason == "localPath");

        var stripped = ConfigPortability.Export(TestData.Config(null, ws), new ExportOptions(StripUsernameHints: true));
        Assert.DoesNotContain("EX\\\\me", stripped.Json);
    }

    [Fact]
    public void Import_preview_reports_conflicts_and_review_counts_without_side_effects()
    {
        var existing = TestData.Config(null, TestData.Workspace("Testing"));
        var imported = TestData.Config([TestData.Exe("e"), TestData.Group("g", TestData.Exe("inner"))], TestData.Workspace("testing", TestData.Exe("w")));
        var preview = ConfigPortability.Preview(existing, ConfigSerializer.Serialize(imported));
        Assert.True(preview.IsValid);
        Assert.Contains(preview.Conflicts, c => c.Kind == "workspaceName");
        Assert.Equal(4, preview.EntryCount);
        Assert.Equal(3, preview.NeedsReviewCount);
    }

    [Fact]
    public void Import_preview_of_garbage_or_invalid_entries_is_not_valid()
    {
        Assert.False(ConfigPortability.Preview(new TaviConfig(), "nope").IsValid);
        var bad = TestData.Config([TestData.Exe(target: @"..\evil.exe")]);
        var preview = ConfigPortability.Preview(new TaviConfig(), ConfigSerializer.Serialize(bad));
        Assert.False(preview.IsValid);
        Assert.NotEmpty(preview.Issues);
    }

    [Fact]
    public void Merge_assigns_new_ids_disables_imports_and_clears_bindings_and_autostart()
    {
        var current = TestData.Config([TestData.Exe("mine")]);
        var imported = TestData.Config([TestData.Exe("e") with { AutoStart = true }],
            TestData.Workspace("W", TestData.Exe("x") with { AutoStart = true }) with { NativeDesktopId = Guid.NewGuid(), AutoStartOnFirstActivation = true });
        var merged = ConfigPortability.Merge(current, imported).Value!;
        Assert.Equal(2, merged.GlobalPins.Count);
        var incomingPin = merged.GlobalPins[1];
        Assert.NotEqual(imported.GlobalPins[0].Id, incomingPin.Id);
        Assert.Equal(ReviewState.NeedsReview, incomingPin.ReviewState);
        Assert.False(incomingPin.AutoStart);
        var ws = merged.Workspaces.Single();
        Assert.NotEqual(imported.Workspaces[0].Id, ws.Id);
        Assert.Null(ws.NativeDesktopId);
        Assert.False(ws.AutoStartOnFirstActivation);
        Assert.False(ws.Pins[0].AutoStart);
        Assert.Equal(ReviewState.Trusted, merged.GlobalPins[0].ReviewState);
    }

    [Fact]
    public void Replace_keeps_local_dock_settings_and_marks_everything_for_review()
    {
        var current = new TaviConfig { Dock = new DockSettings { Theme = ThemeSetting.Dark }, Language = "de" };
        var imported = TestData.Config([TestData.Exe("e")]);
        var replaced = ConfigPortability.Replace(current, imported).Value!;
        Assert.Equal(ThemeSetting.Dark, replaced.Dock.Theme);
        Assert.Equal("de", replaced.Language);
        Assert.Equal(ReviewState.NeedsReview, replaced.GlobalPins[0].ReviewState);
    }

    [Fact]
    public void Folders_urls_and_groups_do_not_need_review_but_executables_scripts_and_shortcuts_do()
    {
        Assert.False(ConfigPortability.RequiresReview(TestData.Group("g")));
        Assert.False(ConfigPortability.RequiresReview(new Pin { Id = Guid.NewGuid(), Kind = ItemKind.Url, Target = "https://example.org" }));
        Assert.False(ConfigPortability.RequiresReview(new Pin { Id = Guid.NewGuid(), Kind = ItemKind.Folder, Target = @"C:\x" }));
        foreach (var kind in new[] { ItemKind.Executable, ItemKind.Script, ItemKind.Shortcut })
            Assert.True(ConfigPortability.RequiresReview(new Pin { Id = Guid.NewGuid(), Kind = kind, Target = @"C:\x" }));
    }

    [Fact]
    public void Marking_reviewed_enables_exactly_that_entry()
    {
        var a = TestData.Exe("a") with { ReviewState = ReviewState.NeedsReview };
        var b = TestData.Exe("b") with { ReviewState = ReviewState.NeedsReview };
        var config = ConfigPortability.MarkReviewed(TestData.Config([a, b]), a.Id);
        Assert.Equal(ReviewState.Trusted, PinTree.Find(config.GlobalPins, a.Id)!.ReviewState);
        Assert.Equal(ReviewState.NeedsReview, PinTree.Find(config.GlobalPins, b.Id)!.ReviewState);
    }
}

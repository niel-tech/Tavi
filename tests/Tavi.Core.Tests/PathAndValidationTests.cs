using Tavi.Core.Model;
using Tavi.Core.Validation;

namespace Tavi.Core.Tests;

public class PathAndValidationTests
{
    [Theory]
    [InlineData(@"C:\Tools\a.exe", TargetKind.LocalAbsolute)]
    [InlineData(@"c:/Tools/a.exe", TargetKind.LocalAbsolute)]
    [InlineData(@"\\server\share\dir\a.exe", TargetKind.Unc)]
    [InlineData(@"\\server\share", TargetKind.Unc)]
    [InlineData(@"\\?\C:\a.exe", TargetKind.Device)]
    [InlineData(@"\\.\pipe\x", TargetKind.Device)]
    [InlineData(@"..\a.exe", TargetKind.Relative)]
    [InlineData("a.exe", TargetKind.Relative)]
    [InlineData("C:a.exe", TargetKind.Relative)]
    [InlineData("shell:startup", TargetKind.UriScheme)]
    [InlineData("ms-settings:display", TargetKind.UriScheme)]
    [InlineData("file:///C:/a.exe", TargetKind.UriScheme)]
    [InlineData("javascript:alert(1)", TargetKind.UriScheme)]
    [InlineData(@"\\server", TargetKind.Invalid)]
    [InlineData(@"\\server\", TargetKind.Invalid)]
    [InlineData("C:\\a\\b|c.exe", TargetKind.Invalid)]
    [InlineData("C:\\a\\b*.exe", TargetKind.Invalid)]
    [InlineData("C:\\a\\\u0001.exe", TargetKind.Invalid)]
    [InlineData("", TargetKind.Invalid)]
    [InlineData(null, TargetKind.Invalid)]
    public void Classifies_targets(string? value, TargetKind expected) => Assert.Equal(expected, PathClassifier.Classify(value));

    [Theory]
    [InlineData("https://example.org/a?b=c", true)]
    [InlineData("http://example.org", true)]
    [InlineData("ftp://example.org", false)]
    [InlineData("file:///C:/a", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("https://user:pw@example.org", false)]
    [InlineData("example.org", false)]
    public void Only_http_and_https_urls_are_accepted(string value, bool ok) => Assert.Equal(ok, PathClassifier.IsHttpUrl(value));

    [Theory]
    [InlineData(@"C:\a\b\c.exe", @"C:\a\b")]
    [InlineData(@"C:\c.exe", @"C:\")]
    [InlineData(@"\\srv\share\dir\x.exe", @"\\srv\share\dir")]
    [InlineData(@"\\srv\share\x.exe", @"\\srv\share")]
    public void Directory_of_a_path(string path, string expected) => Assert.Equal(expected, WindowsPath.GetDirectory(path));

    [Fact]
    public void Valid_default_config_passes() => Assert.True(ConfigValidator.Validate(new TaviConfig()).IsValid);

    [Fact]
    public void Global_may_be_pinned_once()
    {
        var once = new TaviConfig { Dock = new DockSettings { WorkspaceShortcuts = [Guid.Empty] } };
        var twice = new TaviConfig { Dock = new DockSettings { WorkspaceShortcuts = [Guid.Empty, Guid.Empty] } };
        Assert.True(ConfigValidator.Validate(once).IsValid);
        Assert.Contains(ConfigValidator.Validate(twice).Issues, i => i.Code == "dockShortcut");
    }

    [Fact]
    public void Duplicate_ids_are_reported()
    {
        var pin = TestData.Exe();
        var config = TestData.Config([pin, pin]);
        Assert.Contains(ConfigValidator.Validate(config).Issues, i => i.Code == "duplicateId");
    }

    [Fact]
    public void Depth_of_eight_is_allowed_and_nine_is_not()
    {
        Assert.True(ConfigValidator.Validate(TestData.Config([TestData.Nested(8)])).IsValid);
        Assert.Contains(ConfigValidator.Validate(TestData.Config([TestData.Nested(9)])).Issues, i => i.Code == "tooDeep");
    }

    [Fact]
    public void More_than_2000_entries_are_rejected()
    {
        var pins = Enumerable.Range(0, 2001).Select(i => TestData.Exe("p" + i)).ToList();
        Assert.Contains(ConfigValidator.Validate(TestData.Config(pins)).Issues, i => i.Code == "tooManyEntries");
    }

    [Theory]
    [InlineData(ItemKind.Folder, LaunchMode.Elevated)]
    [InlineData(ItemKind.File, LaunchMode.OtherUser)]
    [InlineData(ItemKind.Url, LaunchMode.NetworkOnly)]
    [InlineData(ItemKind.Rdp, LaunchMode.Elevated)]
    public void Association_kinds_only_support_normal_mode(ItemKind kind, LaunchMode mode)
    {
        var target = kind == ItemKind.Url ? "https://example.org" : kind == ItemKind.Rdp ? @"C:\x.rdp" : @"C:\x";
        var pin = new Pin { Id = Guid.NewGuid(), Kind = kind, Name = "x", Target = target, LaunchMode = mode };
        Assert.Contains(ConfigValidator.ValidatePin(pin).Issues, i => i.Code == "modeNotAllowed");
    }

    [Theory]
    [InlineData(@"..\a.exe")]
    [InlineData(@"\\?\C:\a.exe")]
    [InlineData("shell:startup")]
    [InlineData(@"C:\a.txt")]
    [InlineData("")]
    public void Unsafe_or_mismatching_executable_targets_are_rejected(string target) =>
        Assert.False(ConfigValidator.ValidatePin(TestData.Exe(target: target)).IsValid);

    [Fact]
    public void Unc_and_unicode_executable_is_valid() =>
        Assert.True(ConfigValidator.ValidatePin(TestData.Exe(name: "Prüfung 日本", target: @"\\srv\frеigabe\Pröbe.exe")).IsValid);

    [Fact]
    public void Group_with_leaf_fields_is_rejected()
    {
        var group = TestData.Group("g") with { Target = @"C:\x.exe" };
        Assert.Contains(ConfigValidator.ValidatePin(group).Issues, i => i.Code == "groupLeafFields");
    }

    [Fact]
    public void Url_shortcut_cannot_use_identity_modes()
    {
        var pin = new Pin { Id = Guid.NewGuid(), Kind = ItemKind.Shortcut, Name = "u", Target = @"C:\x.url", LaunchMode = LaunchMode.OtherUser };
        Assert.False(ConfigValidator.ValidatePin(pin).IsValid);
    }

    [Fact]
    public void Username_hint_must_not_look_like_a_secret()
    {
        Assert.True(ConfigValidator.ValidatePin(TestData.Exe(mode: LaunchMode.OtherUser) with { UsernameHint = @"EXAMPLE\tester" }).IsValid);
        Assert.False(ConfigValidator.ValidatePin(TestData.Exe(mode: LaunchMode.OtherUser) with { UsernameHint = "user:password" }).IsValid);
    }

    [Fact]
    public void A_native_desktop_can_only_be_bound_once()
    {
        var desktop = Guid.NewGuid();
        var a = TestData.Workspace("a") with { NativeDesktopId = desktop };
        var b = TestData.Workspace("b") with { NativeDesktopId = desktop };
        Assert.Contains(ConfigValidator.Validate(TestData.Config(null, a, b)).Issues, i => i.Code == "duplicateBinding");
    }

    [Fact]
    public void Custom_pin_icons_validate_keys_and_hex_colors()
    {
        Assert.True(ConfigValidator.ValidatePin(TestData.Exe() with { Icon = new PinIcon(PinIconKind.WindowsGlyph, "E756") }).IsValid);
        Assert.False(ConfigValidator.ValidatePin(TestData.Exe() with { Icon = new PinIcon(PinIconKind.WindowsGlyph, "nope") }).IsValid);

        Assert.True(ConfigValidator.ValidatePin(TestData.Exe() with { Icon = new PinIcon(PinIconKind.CustomSvg, "terminal", "#FFFFFF", "#0078D4") }).IsValid);
        Assert.False(ConfigValidator.ValidatePin(TestData.Exe() with { Icon = new PinIcon(PinIconKind.CustomSvg, "unknown") }).IsValid);
        Assert.False(ConfigValidator.ValidatePin(TestData.Exe() with { Icon = new PinIcon(PinIconKind.CustomSvg, "terminal", "red", null) }).IsValid);
        Assert.False(ConfigValidator.ValidatePin(TestData.Exe() with { Icon = new PinIcon(PinIconKind.CustomSvg, "terminal", null, "#12") }).IsValid);

        var pin = TestData.Exe() with { Name = "PowerShell Terminal" };
        Assert.Equal("terminal", IconCatalog.Suggest(IconCatalog.CustomSvgs, pin)[0].Key);
    }
}

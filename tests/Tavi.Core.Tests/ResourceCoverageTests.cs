using System.Text.RegularExpressions;
using System.Xml.Linq;
using Tavi.Core;
using Tavi.Core.Model;

namespace Tavi.Core.Tests;

/// <summary>
/// The UI reads strings at run time, so a missing key would only show up as a raw key on screen. These tests read the
/// .resx files and the UI sources directly (no WinUI needed) and fail on any gap between code and both languages.
/// </summary>
public sealed partial class ResourceCoverageTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Tavi.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Tavi.sln not found above the test output.");
    }

    private static HashSet<string> Keys(string file) =>
        XDocument.Load(Path.Combine(RepoRoot(), "src", "Tavi.App", "Resources", file)).Root!
            .Elements("data").Select(e => e.Attribute("name")!.Value).ToHashSet();

    [GeneratedRegex("""(?:Loc\.(?:Get|Format)|Tip\([A-Za-z]+,)\s*\(?\s*"([^"]+)"|\bMode\("([^"]+)"|\bTip\([A-Za-z]+, "([^"]+)"|\bkey\s*=\s*"([^"]+)"|"((?:menu|dock|entries|ws|io|diag|popup|tray|launch|startup|drop|nav|state|settings|common|error)\.[A-Za-z.]+)"\)""")]
    private static partial Regex KeyPattern();

    [Fact]
    public void BothLanguagesHaveTheSameKeys()
    {
        var en = Keys("Strings.resx");
        var de = Keys("Strings.de.resx");
        Assert.Empty(en.Except(de));
        Assert.Empty(de.Except(en));
    }

    [Fact]
    public void EveryLiteralKeyUsedInCodeExists()
    {
        var known = Keys("Strings.resx");
        var missing = new SortedSet<string>();
        var found = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src", "Tavi.App"), "*.cs", SearchOption.AllDirectories)
                     .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
        {
            foreach (Match m in KeyPattern().Matches(File.ReadAllText(file)))
            {
                var key = m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value;
                found++;
                // Prefixes of keys built from an enum value ("kind." + kind) end with a dot and are covered below.
                if (!key.EndsWith('.') && !known.Contains(key)) missing.Add($"{key}  ({Path.GetFileName(file)})");
            }
        }

        // Guards the scanner itself: a broken pattern would otherwise pass vacuously.
        Assert.True(found > 150, $"scanner found only {found} keys");
        Assert.Empty(missing);
    }

    [Fact]
    public void KeysBuiltFromEnumsExist()
    {
        var known = Keys("Strings.resx");
        var expected = new List<string>();
        expected.AddRange(Enum.GetNames<ItemKind>().Select(n => "kind." + n));
        expected.AddRange(Enum.GetNames<LaunchMode>().Select(n => "mode." + n));
        expected.AddRange(Enum.GetNames<ThemeSetting>().Select(n => "theme." + n));
        expected.AddRange(Enum.GetNames<WindowShowState>().Select(n => "state." + n));
        expected.AddRange(Enum.GetNames<LaunchErrorCode>().Select(n => "launch.error." + n));
        expected.AddRange(["language.system", "language.en", "language.de", "dock.mode.supplementary", "dock.mode.taskbarHidden", "dock.taskbar", "io.reason.localPath", "io.reason.usernameHint"]);
        // The startup page builds these keys from the registration state and from the error codes of the adapter.
        expected.AddRange(new[] { "absent", "registered", "repairable", "conflict", "error" }.Select(s => "startup.state." + s));
        expected.AddRange(new[] { "unavailable", "conflict", "repairNeeded", "notRepairable", "denied", "com", "io", "timeout" }.Select(c => "startup.error." + c));
        Assert.Empty(expected.Except(known));
    }
}

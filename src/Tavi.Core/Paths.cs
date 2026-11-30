using System.Text.RegularExpressions;

namespace Tavi.Core;

public enum TargetKind
{
    LocalAbsolute,
    Unc,
    /// <summary>Anything that is not absolute, including drive-relative forms such as "C:foo".</summary>
    Relative,
    /// <summary>\\?\ and \\.\ device paths are rejected for launching (docs/05).</summary>
    Device,
    /// <summary>A URI-like scheme such as shell:, ms-settings: or file:. Only http(s) is accepted, and only for URL pins.</summary>
    UriScheme,
    Invalid,
}

/// <summary>
/// Windows path classification that does not depend on the host OS, so the same rules run in unit tests anywhere.
/// It never touches the file system or the network.
/// </summary>
public static partial class PathClassifier
{
    private const string InvalidPathChars = "<>\"|?*";

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]+:")]
    private static partial Regex SchemePattern();

    public static TargetKind Classify(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return TargetKind.Invalid;
        foreach (var ch in value)
        {
            if (ch < 0x20) return TargetKind.Invalid;
        }

        if (value.StartsWith(@"\\?\", StringComparison.Ordinal) || value.StartsWith(@"\\.\", StringComparison.Ordinal)
            || value.StartsWith("//?/", StringComparison.Ordinal) || value.StartsWith("//./", StringComparison.Ordinal))
        {
            return TargetKind.Device;
        }

        if (value.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var parts = value[2..].Split('\\');
            if (parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0) return TargetKind.Invalid;
            return ContainsInvalid(value[2..], allowColon: false) ? TargetKind.Invalid : TargetKind.Unc;
        }

        if (value.Length >= 3 && IsAsciiLetter(value[0]) && value[1] == ':' && (value[2] == '\\' || value[2] == '/'))
        {
            return ContainsInvalid(value[2..], allowColon: false) ? TargetKind.Invalid : TargetKind.LocalAbsolute;
        }

        if (SchemePattern().IsMatch(value)) return TargetKind.UriScheme;
        return TargetKind.Relative;
    }

    public static bool IsAbsoluteFilePath(string? value) => Classify(value) is TargetKind.LocalAbsolute or TargetKind.Unc;

    /// <summary>http or https, absolute, with a host and without embedded credentials.</summary>
    public static bool IsHttpUrl(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > Limits.MaxTargetLength) return false;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return false;
        return (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
               && uri.Host.Length > 0 && string.IsNullOrEmpty(uri.UserInfo);
    }

    private static bool ContainsInvalid(string value, bool allowColon)
    {
        foreach (var ch in value)
        {
            if (InvalidPathChars.Contains(ch) || (!allowColon && ch == ':')) return true;
        }

        return false;
    }

    private static bool IsAsciiLetter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
}

/// <summary>Backslash-based path helpers with Windows semantics regardless of the host OS.</summary>
public static class WindowsPath
{
    public static string GetFileName(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var i = trimmed.LastIndexOfAny(['\\', '/']);
        return i < 0 ? trimmed : trimmed[(i + 1)..];
    }

    public static string GetExtension(string path)
    {
        var name = GetFileName(path);
        var i = name.LastIndexOf('.');
        return i <= 0 ? "" : name[i..];
    }

    /// <summary>Parent directory; for a drive root or a UNC share root the path itself is returned.</summary>
    public static string GetDirectory(string path)
    {
        var trimmed = path.TrimEnd('\\', '/');
        var i = trimmed.LastIndexOfAny(['\\', '/']);
        if (i < 0) return path;
        var parent = trimmed[..i];
        if (parent.Length == 2 && parent[1] == ':') return parent + "\\";
        if (parent.StartsWith(@"\\", StringComparison.Ordinal) && parent[2..].Split('\\').Length < 2) return trimmed;
        return parent;
    }

    public static bool HasExtension(string path, params string[] extensions) =>
        extensions.Any(e => string.Equals(GetExtension(path), e, StringComparison.OrdinalIgnoreCase));
}

namespace Tavi.Core.Model;

/// <summary>
/// Creates a pin from something the user dropped or picked. Kind is derived from the extension and the caller's knowledge
/// of whether the path is a directory; the pin is trusted because the user created it right now (imports use NeedsReview).
/// Nothing is executed or probed here, and a network path is never touched.
/// </summary>
public static class PinFactory
{
    public static Pin FromPath(string path, bool isDirectory)
    {
        var trimmed = path.Trim().TrimEnd('\\', '/');
        // Manual split: Path.GetFileName treats "\\server\share" and drive roots as roots and returns an empty name.
        var fileName = trimmed[(trimmed.LastIndexOfAny(['\\', '/']) + 1)..];
        if (fileName.Length == 0) fileName = trimmed;

        var kind = isDirectory ? ItemKind.Folder : System.IO.Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".exe" or ".com" => ItemKind.Executable,
            ".lnk" or ".url" => ItemKind.Shortcut,
            ".ps1" => ItemKind.Script,
            ".rdp" => ItemKind.Rdp,
            _ => ItemKind.File,
        };

        var name = kind is ItemKind.Folder ? fileName : System.IO.Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(name)) name = fileName;
        return new Pin
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            Name = name.Length > Limits.MaxNameLength ? name[..Limits.MaxNameLength] : name,
            // "D:" alone is drive-relative; a drive root must keep its separator to stay an absolute path.
            Target = isDirectory ? (trimmed.Length == 2 && trimmed[1] == ':' ? trimmed + "\\" : trimmed) : path,
        };
    }

    public static Pin NewGroup(string name) => new() { Id = Guid.NewGuid(), Kind = ItemKind.Group, Name = name, Children = [] };

    public static Pin FromUrl(string url) => new() { Id = Guid.NewGuid(), Kind = ItemKind.Url, Name = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url, Target = url };
}

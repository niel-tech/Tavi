using System.Globalization;

namespace Tavi.Core.Model;

public sealed record IconCatalogEntry(string Key, string LabelDe, string LabelEn, string Data, params string[] Tags);

/// <summary>
/// Built-in Windows glyph and vector SVG icon catalogs for pinned entries. Suggestions are ordered by matching the
/// pin's name and kind against tags so the first five entries fit the item without requiring a search.
/// </summary>
public static class IconCatalog
{
    /// <summary>Windows Segoe Fluent / MDL2 codepoints (4-digit hex keys).</summary>
    public static readonly IReadOnlyList<IconCatalogEntry> WindowsGlyphs =
    [
        new("E71D", "Anwendung", "Application", "\uE71D", "exe", "app", "program", "tool"),
        new("E756", "Terminal", "Terminal", "\uE756", "cmd", "powershell", "pwsh", "terminal", "shell", "script", "console", "bash", "git"),
        new("E8B7", "Ordner", "Folder", "\uE8B7", "folder", "dir", "archive", "share", "unc", "explorer"),
        new("E8A5", "Dokument", "Document", "\uE8A5", "file", "doc", "text", "note", "pdf", "word", "log"),
        new("E774", "Globus", "Globe", "\uE774", "url", "web", "browser", "http", "edge", "chrome", "firefox", "net"),
        new("E943", "Code", "Code", "\uE943", "code", "dev", "ide", "studio", "cursor", "vscode", "script"),
        new("E7F4", "Remote-Desktop", "Remote Desktop", "\uE7F4", "rdp", "remote", "server", "desktop", "vm", "host"),
        new("E713", "Einstellungen", "Settings", "\uE713", "config", "settings", "setup", "admin", "manage"),
        new("E83D", "Schild", "Shield", "\uE83D", "admin", "security", "uac", "shield", "auth", "vault"),
        new("E968", "Server", "Server", "\uE968", "server", "db", "database", "sql", "archive", "network"),
        new("E715", "E-Mail", "Mail", "\uE715", "mail", "outlook", "inbox", "message"),
        new("E787", "Kalender", "Calendar", "\uE787", "calendar", "date", "schedule", "meeting"),
        new("E753", "Wolke", "Cloud", "\uE753", "cloud", "sync", "onedrive", "azure", "backup"),
        new("E8F1", "Sammlung", "Collection", "\uE8F1", "group", "library", "collection", "archive"),
        new("E721", "Suche", "Search", "\uE721", "search", "find", "explorer", "inspect"),
        new("E90F", "Werkzeug", "Tools", "\uE90F", "tool", "repair", "build", "util", "config"),
        new("E72E", "Schloss", "Lock", "\uE72E", "lock", "key", "password", "secret", "keepass"),
        new("E8BD", "Chat", "Chat", "\uE8BD", "chat", "teams", "slack", "talk"),
        new("E945", "Blitz", "Lightning", "\uE945", "fast", "run", "auto", "power"),
        new("E734", "Stern", "Star", "\uE734", "favorite", "star", "top", "pin"),
    ];

    /// <summary>Crisp 24x24 vector SVG paths.</summary>
    public static readonly IReadOnlyList<IconCatalogEntry> CustomSvgs =
    [
        new("app", "App-Fenster", "App window", "M3,5 C3,3.9 3.9,3 5,3 L19,3 C20.1,3 21,3.9 21,5 L21,19 C21,20.1 20.1,21 19,21 L5,21 C3.9,21 3,20.1 3,19 Z M5,8 L5,19 L19,19 L19,8 Z M6,5 A1,1 0 1 0 6,7 A1,1 0 1 0 6,5 Z M9,5 A1,1 0 1 0 9,7 A1,1 0 1 0 9,5 Z", "exe", "app", "program", "window"),
        new("terminal", "Terminal", "Terminal", "M3,5 C3,3.9 3.9,3 5,3 L19,3 C20.1,3 21,3.9 21,5 L21,19 C21,20.1 20.1,21 19,21 L5,21 C3.9,21 3,20.1 3,19 Z M5,5 L5,19 L19,19 L19,5 Z M7.5,8.5 L11.5,12 L7.5,15.5 L8.8,16.8 L14.2,12 L8.8,7.2 Z M13,15 L17,15 L17,16.8 L13,16.8 Z", "cmd", "powershell", "pwsh", "terminal", "shell", "script", "console", "bash"),
        new("folder", "Ordner", "Folder", "M2,6 C2,4.9 2.9,4 4,4 L9.5,4 L11.5,6 L20,6 C21.1,6 22,6.9 22,8 L22,18 C22,19.1 21.1,20 20,20 L4,20 C2.9,20 2,19.1 2,18 Z", "folder", "dir", "archive", "share", "unc", "explorer"),
        new("database", "Datenbank", "Database", "M12,3 C7.6,3 4,4.6 4,6.5 L4,17.5 C4,19.4 7.6,21 12,21 C16.4,21 20,19.4 20,17.5 L20,6.5 C20,4.6 16.4,3 12,3 Z M12,5 C15.6,5 18,6 18,6.5 C18,7 15.6,8 12,8 C8.4,8 6,7 6,6.5 C6,6 8.4,5 12,5 Z M18,12 C18,12.7 15.6,13.8 12,13.8 C8.4,13.8 6,12.7 6,12 L6,9.4 C7.5,10.2 9.7,10.6 12,10.6 C14.3,10.6 16.5,10.2 18,9.4 Z M18,17.5 C18,18.2 15.6,19.2 12,19.2 C8.4,19.2 6,18.2 6,17.5 L6,14.8 C7.5,15.6 9.7,16 12,16 C14.3,16 16.5,15.6 18,14.8 Z", "db", "database", "sql", "archive", "data", "server", "config"),
        new("globe", "Globus", "Globe", "M12,2 C6.5,2 2,6.5 2,12 C2,17.5 6.5,22 12,22 C17.5,22 22,17.5 22,12 C22,6.5 17.5,2 12,2 Z M19.9,11 L16.9,11 C16.7,8.7 15.9,6.6 14.7,4.9 C17.5,5.9 19.5,8.2 19.9,11 Z M12,4.1 C13.5,5.9 14.6,8.3 14.9,11 L9.1,11 C9.4,8.3 10.5,5.9 12,4.1 Z M4.1,13 L7.1,13 C7.3,15.3 8.1,17.4 9.3,19.1 C6.5,18.1 4.5,15.8 4.1,13 Z M7.1,11 L4.1,11 C4.5,8.2 6.5,5.9 9.3,4.9 C8.1,6.6 7.3,8.7 7.1,11 Z M12,19.9 C10.5,18.1 9.4,15.7 9.1,13 L14.9,13 C14.6,15.7 13.5,18.1 12,19.9 Z M14.7,19.1 C15.9,17.4 16.7,15.3 16.9,13 L19.9,13 C19.5,15.8 17.5,18.1 14.7,19.1 Z", "url", "web", "browser", "http", "edge", "chrome", "firefox"),
        new("code", "Code", "Code", "M8.6,16.6 L4,12 L8.6,7.4 L7.2,6 L1.2,12 L7.2,18 Z M15.4,16.6 L20,12 L15.4,7.4 L16.8,6 L22.8,12 L16.8,18 Z M13.6,5 L10.2,19 L8.4,18.5 L11.8,4.5 Z", "code", "dev", "ide", "studio", "cursor", "vscode", "git"),
        new("gear", "Zahnrad", "Gear", "M19.4,13 C19.5,12.7 19.5,12.3 19.5,12 C19.5,11.7 19.5,11.3 19.4,11 L21.5,9.4 C21.7,9.2 21.8,8.9 21.6,8.7 L19.6,5.3 C19.5,5.1 19.2,5 19,5.1 L16.5,6.1 C16,5.7 15.4,5.4 14.8,5.1 L14.4,2.5 C14.4,2.2 14.1,2 13.9,2 L9.9,2 C9.6,2 9.4,2.2 9.4,2.5 L9,5.1 C8.4,5.4 7.8,5.7 7.3,6.1 L4.8,5.1 C4.6,5 4.3,5.1 4.2,5.3 L2.2,8.7 C2,8.9 2.1,9.2 2.3,9.4 L4.4,11 C4.3,11.3 4.3,11.7 4.3,12 C4.3,12.3 4.3,12.7 4.4,13 L2.3,14.6 C2.1,14.8 2,15.1 2.2,15.3 L4.2,18.7 C4.3,18.9 4.6,19 4.8,18.9 L7.3,17.9 C7.8,18.3 8.4,18.6 9,18.9 L9.4,21.5 C9.4,21.8 9.7,22 9.9,22 L13.9,22 C14.2,22 14.4,21.8 14.4,21.5 L14.8,18.9 C15.4,18.6 16,18.3 16.5,17.9 L19,18.9 C19.2,19 19.5,18.9 19.6,18.7 L21.6,15.3 C21.8,15.1 21.7,14.8 21.5,14.6 Z M12,15.5 C10.1,15.5 8.5,13.9 8.5,12 C8.5,10.1 10.1,8.5 12,8.5 C13.9,8.5 15.5,10.1 15.5,12 C15.5,13.9 13.9,15.5 12,15.5 Z", "config", "settings", "setup", "admin", "manage", "explorer"),
        new("shield", "Schild", "Shield", "M12,2 L4,5.5 L4,11.5 C4,16.5 7.4,21.1 12,22.5 C16.6,21.1 20,16.5 20,11.5 L20,5.5 Z M10.6,16.2 L7,12.6 L8.4,11.2 L10.6,13.4 L15.6,8.4 L17,9.8 Z", "admin", "security", "uac", "shield", "auth"),
        new("server", "Server", "Server", "M4,4 C4,3.4 4.4,3 5,3 L19,3 C19.6,3 20,3.4 20,4 L20,9 C20,9.6 19.6,10 19,10 L5,10 C4.4,10 4,9.6 4,9 Z M6,6 L6,7 L8,7 L8,6 Z M4,14 C4,13.4 4.4,13 5,13 L19,13 C19.6,13 20,13.4 20,14 L20,19 C20,19.6 19.6,20 19,20 L5,20 C4.4,20 4,19.6 4,19 Z M6,16 L6,17 L8,17 L8,16 Z", "server", "rdp", "remote", "host", "vm", "network"),
        new("document", "Dokument", "Document", "M6,2 C4.9,2 4,2.9 4,4 L4,20 C4,21.1 4.9,22 6,22 L18,22 C19.1,22 20,21.1 20,20 L20,8 L14,2 Z M13,3.5 L18.5,9 L13,9 Z M8,13 L16,13 L16,15 L8,15 Z M8,17 L14,17 L14,19 L8,19 Z", "file", "doc", "text", "note", "pdf", "word", "log"),
        new("archive", "Archiv", "Archive", "M3,4 L21,4 L21,8 L3,8 Z M4,9 L20,9 L20,20 L4,20 Z M9,12 L15,12 L15,14 L9,14 Z", "archive", "zip", "backup", "box", "storage"),
        new("cloud", "Wolke", "Cloud", "M6.5,19 C4,19 2,17 2,14.5 C2,12.2 3.7,10.3 6,10 C6.7,6.6 9.7,4 13.3,4 C17.3,4 20.5,7.2 20.5,11.2 C21.4,11.8 22,12.8 22,14 C22,16.8 19.8,19 17,19 Z", "cloud", "sync", "onedrive", "azure", "backup"),
        new("bolt", "Blitz", "Lightning", "M13,2 L4,14 L11,14 L10,22 L20,10 L13,10 Z", "fast", "run", "power", "auto", "build"),
        new("lock", "Schloss", "Lock", "M6,10 L6,8 C6,4.7 8.7,2 12,2 C15.3,2 18,4.7 18,8 L18,10 L19,10 C20.1,10 21,10.9 21,12 L21,20 C21,21.1 20.1,22 19,22 L5,22 C3.9,22 3,21.1 3,20 L3,12 C3,10.9 3.9,10 5,10 Z M8,10 L16,10 L16,8 C16,5.8 14.2,4 12,4 C9.8,4 8,5.8 8,8 Z", "lock", "key", "password", "secret", "keepass"),
        new("mail", "E-Mail", "Mail", "M3,5 C2.4,5 2,5.4 2,6 L2,18 C2,18.6 2.4,19 3,19 L21,19 C21.6,19 22,18.6 22,18 L22,6 C22,5.4 21.6,5 21,5 Z M4,7 L12,12.5 L20,7 L20,9 L12,14.5 L4,9 Z", "mail", "outlook", "inbox", "message"),
        new("wrench", "Werkzeug", "Wrench", "M21.7,18.9 L14.4,11.6 C15,10.1 14.7,8.3 13.5,7.1 C12.1,5.7 10,5.5 8.4,6.4 L11,9 L9,11 L6.4,8.4 C5.5,10 5.7,12.1 7.1,13.5 C8.3,14.7 10.1,15 11.6,14.4 L18.9,21.7 C19.3,22.1 19.9,22.1 20.3,21.7 L21.7,20.3 C22.1,19.9 22.1,19.3 21.7,18.9 Z", "tool", "repair", "util", "build"),
        new("chart", "Diagramm", "Chart", "M3,19 L21,19 L21,21 L3,21 Z M5,12 L8,12 L8,18 L5,18 Z M10.5,7 L13.5,7 L13.5,18 L10.5,18 Z M16,4 L19,4 L19,18 L16,18 Z", "chart", "report", "analytics", "excel", "stats"),
        new("star", "Stern", "Star", "M12,2 L15.1,8.3 L22,9.3 L17,14.1 L18.2,21 L12,17.7 L5.8,21 L7,14.1 L2,9.3 L8.9,8.3 Z", "favorite", "star", "top", "pin"),
        new("chat", "Chat", "Chat", "M3,4 C2.4,4 2,4.4 2,5 L2,17 C2,17.6 2.4,18 3,18 L6,18 L6,22 L11,18 L21,18 C21.6,18 22,17.6 22,17 L22,5 C22,4.4 21.6,4 21,4 Z", "chat", "teams", "slack", "talk"),
        new("user", "Benutzer", "User", "M12,12 C14.8,12 17,9.8 17,7 C17,4.2 14.8,2 12,2 C9.2,2 7,4.2 7,7 C7,9.8 9.2,12 12,12 Z M12,14 C8,14 4,16 4,19 L4,21 L20,21 L20,19 C20,16 16,14 12,14 Z", "user", "account", "admin", "profile"),
    ];

    public static readonly IReadOnlyList<string> ColorSwatches =
    [
        "#FFFFFF", "#1F1F1F", "#0078D4", "#0099BC", "#107C10",
        "#D13438", "#FF8C00", "#FFB900", "#8764B8", "#E3008C",
    ];

    public static IconCatalogEntry? FindWindowsGlyph(string? key) =>
        key is null ? null : WindowsGlyphs.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));

    public static IconCatalogEntry? FindCustomSvg(string? key) =>
        key is null ? null : CustomSvgs.FirstOrDefault(e => string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));

    public static bool IsValidHexColor(string? value)
    {
        if (string.IsNullOrEmpty(value) || value[0] != '#') return false;
        if (value.Length is not (7 or 9)) return false;
        for (var i = 1; i < value.Length; i++)
        {
            var c = value[i];
            var hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!hex) return false;
        }

        return true;
    }

    public static bool IsValidGlyphKey(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length is >= 4 and <= 5 && int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var cp) && cp is >= 0xE000 and <= 0xFFFF;

    public static string? GlyphString(string? key) =>
        IsValidGlyphKey(key) ? char.ConvertFromUtf32(int.Parse(key!, NumberStyles.HexNumber, CultureInfo.InvariantCulture)) : null;

    /// <summary>Orders a catalog so the best matches for a pin come first (used to show 5 suggestions before "more").</summary>
    public static IReadOnlyList<IconCatalogEntry> Suggest(IReadOnlyList<IconCatalogEntry> catalog, Pin pin)
    {
        var kindTag = pin.Kind switch
        {
            ItemKind.Folder => "folder",
            ItemKind.Url => "url",
            ItemKind.Script => "script",
            ItemKind.Rdp => "rdp",
            ItemKind.File => "file",
            ItemKind.Group => "group",
            _ => "exe",
        };
        return Suggest(catalog, $"{pin.Name} {pin.Target} {pin.Kind}", kindTag);
    }

    /// <summary>Orders a catalog so the best matches for a name or query come first.</summary>
    public static IReadOnlyList<IconCatalogEntry> Suggest(IReadOnlyList<IconCatalogEntry> catalog, string query, string defaultTag)
    {
        var haystack = query.ToLowerInvariant();
        return catalog
            .Select((entry, index) => (entry, index, score: Score(entry, haystack, defaultTag)))
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.index)
            .Select(x => x.entry)
            .ToList();
    }

    private static int Score(IconCatalogEntry entry, string haystack, string kindTag)
    {
        var score = 0;
        foreach (var tag in entry.Tags)
        {
            if (haystack.Contains(tag, StringComparison.Ordinal)) score += 3;
            if (tag == kindTag) score += 2;
        }

        return score;
    }
}

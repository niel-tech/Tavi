using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Tavi.Core.Model;

namespace Tavi.Core.Serialization;

/// <summary>Strict, deterministic JSON for the settings file. The schema is documented in schemas/settings.schema.json.</summary>
public static class ConfigSerializer
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            // Unknown members in a known schema version mean a hand-edit or a different tool: refuse instead of dropping data.
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true,
            PropertyNameCaseInsensitive = false,
            NumberHandling = JsonNumberHandling.Strict,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return options;
    }

    public static string Serialize(TaviConfig config) => JsonSerializer.Serialize(config, Options);

    public static Result<TaviConfig> Deserialize(string json) => Deserialize(System.Text.Encoding.UTF8.GetBytes(json));

    public static Result<TaviConfig> Deserialize(ReadOnlySpan<byte> utf8)
    {
        if (utf8.Length > Limits.MaxFileBytes)
            return Result<TaviConfig>.Fail("tooLarge", $"The file is larger than {Limits.MaxFileBytes / (1024 * 1024)} MiB.");
        try
        {
            var root = JsonNode.Parse(utf8, documentOptions: new JsonDocumentOptions { MaxDepth = 64 }) as JsonObject;
            if (root is null
                || !root.TryGetPropertyValue("schemaVersion", out var versionNode) || versionNode is not JsonValue versionValue
                || versionValue.GetValueKind() != JsonValueKind.Number || !versionValue.TryGetValue(out int number))
            {
                return Result<TaviConfig>.Fail("corrupt", "The settings file has no valid schemaVersion.");
            }

            if (number == 1) root = MigrateFromV1(root);
            else if (number != TaviConfig.CurrentSchemaVersion)
            {
                return Result<TaviConfig>.Fail("unsupportedSchema",
                    $"The settings file uses schema version {number}, this Tavi understands {TaviConfig.CurrentSchemaVersion}. Install a newer Tavi or restore a backup.");
            }

            MigrateRemovedModes(root);
            var config = root.Deserialize<TaviConfig>(Options);
            return config is null ? Result<TaviConfig>.Fail("corrupt", "The settings file is empty.") : Result<TaviConfig>.Ok(config);
        }
        catch (JsonException ex)
        {
            return Result<TaviConfig>.Fail("corrupt", "The settings file is not valid: " + ex.Message);
        }
    }

    /// <summary>
    /// The secondary mode ("primary") was removed. Its stored value becomes "supplementary", which never changes the native
    /// taskbar. Taking the taskbar-hidden mode would hide the user's taskbar without a new choice, so it is not inferred.
    /// </summary>
    private static void MigrateRemovedModes(JsonObject root)
    {
        if (root["dock"] is JsonObject dock && dock["mode"] is JsonValue mode && mode.TryGetValue<string>(out var name) && name == "primary")
            dock["mode"] = "supplementary";
    }

    /// <summary>
    /// Schema 1 stored a reuse policy per entry. Reuse is now decided per launch (docs/05), so that member is removed
    /// before the strict mapping. Every other unknown member still makes the file invalid.
    /// </summary>
    private static JsonObject MigrateFromV1(JsonObject root)
    {
        RemoveMember(root, "reusePolicy");
        root["schemaVersion"] = TaviConfig.CurrentSchemaVersion;
        return root;
    }

    private static void RemoveMember(JsonNode? node, string name)
    {
        switch (node)
        {
            case JsonObject obj:
                obj.Remove(name);
                foreach (var child in obj) RemoveMember(child.Value, name);
                break;
            case JsonArray array:
                foreach (var child in array) RemoveMember(child, name);
                break;
        }
    }
}

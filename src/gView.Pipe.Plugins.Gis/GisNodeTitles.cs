using gView.Pipe.Abstraction.Nodes;
using System.Reflection;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

/// <summary>
/// Titles of the GIS nodes from their parameters, e.g. "lv_lines (Update)" (gview-pipe: IPipeNodeTitle).
/// The editor names a node after it until the user renames it.
/// </summary>
static internal class GisNodeTitles
{
    /// <summary>"name (operation)", or null without a name.</summary>
    static public string? Of(JsonObject parameters, string nameKey, string? operation)
    {
        var name = Text(parameters[nameKey]);
        if (name is null)
        {
            return null;
        }
        return operation is null ? name : $"{name} ({operation})";
    }

    /// <summary>The label of the enum value in the parameters (its <c>[PipeEnumValue]</c> label, or its name), or of the default.</summary>
    static public string Label<TEnum>(JsonObject parameters, string key, TEnum fallback) where TEnum : struct, Enum
    {
        var value = Enum.TryParse<TEnum>(Text(parameters[key]), ignoreCase: true, out var parsed) ? parsed : fallback;
        var name = value.ToString();
        return typeof(TEnum).GetField(name)?.GetCustomAttribute<PipeEnumValueAttribute>()?.Label ?? name;
    }

    static public string? Text(JsonNode? node)
        => node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;
}

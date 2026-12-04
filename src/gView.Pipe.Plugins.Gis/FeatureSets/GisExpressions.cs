using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.FeatureSets;

/// <summary>What the expressions of a node need from a feature of a record set (gview-pipe ADR 0049).</summary>
static internal class GisExpressions
{
    /// <summary>Whether an expression reads the geometry; only then the item of a feature gets it as GeoJSON.</summary>
    static public bool MentionsGeometry(JsonNode? parameters)
        => Strings(parameters).Any(s => s.Contains("{{", StringComparison.Ordinal)
                                        && (s.Contains("geometry", StringComparison.Ordinal) || s.Contains("$input", StringComparison.Ordinal)));

    static private IEnumerable<string> Strings(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject json:
                foreach (var (_, value) in json)
                {
                    foreach (var text in Strings(value))
                    {
                        yield return text;
                    }
                }
                break;
            case JsonArray array:
                foreach (var value in array)
                {
                    foreach (var text in Strings(value))
                    {
                        yield return text;
                    }
                }
                break;
            case JsonValue value when value.TryGetValue<string>(out var text):
                yield return text;
                break;
        }
    }
}

using gView.Framework.Core.Geometry;
using gView.Pipe.Abstraction;
using gView.Pipe.Plugins.Gis.FeatureSets;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

/// <summary>
/// The schema of a new file from what is written into it (ADR 0010): the geometry type of the geometries, the srs of the
/// items and one field per property, its type guessed from the values of the first <see cref="SampleSize"/> features.
/// A record set names text and dates in its fields, which win over the values.
/// </summary>
static internal class GisSchemaGuess
{
    public const int SampleSize = 1000;

    /// <summary>Text fields get at least this size when more features follow than were looked at; a shape file allows no more.</summary>
    public const int UnseenTextSize = 254;

    static public async Task<JsonObject> FromInputAsync(GisInput input, string name, int itemSrs, CancellationToken cancellationToken)
    {
        var guess = new Guess();
        if (input.IsSets)
        {
            foreach (var set in input.Items)
            {
                guess.Hints(set.Json["fields"] as JsonArray);
            }
            await foreach (var feature in input.RawFeaturesAsync(cancellationToken: cancellationToken))
            {
                if (guess.Count >= SampleSize)
                {
                    guess.More = true;
                    break;
                }
                guess.Add(feature.Properties, TryGeometry(() => feature.GViewGeometry()), feature.Srs);
            }
        }
        else
        {
            foreach (var item in input.Items.Take(SampleSize))
            {
                guess.Add(item.Json["properties"] as JsonObject, TryGeometry(() => GisGeoJson.ToGeometry(item.Json["geometry"])),
                    GisSpatialReferences.ToEpsg(item.Json["srs"]));
            }
            guess.More = input.Items.Count > SampleSize;
        }
        return guess.ToSchema(name, itemSrs);
    }

    // a geometry that can't be read is no hint; writing reports it
    static private IGeometry? TryGeometry(Func<IGeometry?> read)
    {
        try
        {
            return read();
        }
        catch (PipeException)
        {
            return null;
        }
    }

    private enum Kind { None, Boolean, Integer, BigInteger, Double, Date, Text }

    private sealed class Field(string name)
    {
        public string Name { get; } = name;
        public Kind Kind { get; set; }
        public Kind? Hint { get; set; }
        public int Length { get; set; }
    }

    private sealed class Guess
    {
        private readonly List<Field> _fields = new();
        private readonly Dictionary<string, Field> _byName = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _geometries = new();
        private int? _srs;

        public int Count { get; private set; }
        public bool More { get; set; }

        private Field FieldOf(string name)
        {
            if (!_byName.TryGetValue(name, out var field))
            {
                field = new Field(name);
                _byName[name] = field;
                _fields.Add(field);
            }
            return field;
        }

        /// <summary>The fields of a record set, e.g. <c>{ "name": "properties.code", "type": "string" }</c>.</summary>
        public void Hints(JsonArray? fields)
        {
            foreach (var node in fields ?? [])
            {
                var name = node?["name"]?.ToString() ?? "";
                if (!name.StartsWith("properties.", StringComparison.Ordinal))
                {
                    continue;
                }
                var field = FieldOf(name["properties.".Length..]);
                field.Hint = node?["type"]?.ToString() switch
                {
                    "string" => Kind.Text,
                    "dateTime" => Kind.Date,
                    _ => field.Hint
                };
            }
        }

        public void Add(JsonObject? properties, IGeometry? geometry, int? srs)
        {
            Count++;
            _srs ??= srs;
            if (geometry is not null)
            {
                _geometries.Add(geometry switch
                {
                    IMultiPoint => "multipoint",
                    IPoint => "point",
                    IPolyline => "polyline",
                    IPolygon => "polygon",
                    IAggregateGeometry => "aggregate",
                    _ => "unknown"
                });
            }
            foreach (var (name, value) in properties ?? [])
            {
                var field = FieldOf(name);
                var (kind, length) = KindOf(value);
                field.Kind = Combine(field.Kind, kind);
                field.Length = Math.Max(field.Length, length);
            }
        }

        static private (Kind Kind, int Length) KindOf(JsonNode? value)
        {
            if (value is null)
            {
                return (Kind.None, 0);
            }
            if (value is not JsonValue json)
            {
                return (Kind.Text, value.ToJsonString().Length);
            }
            switch (json.GetValueKind())
            {
                case JsonValueKind.True:
                case JsonValueKind.False:
                    return (Kind.Boolean, 0);
                case JsonValueKind.Number:
                    var text = json.ToJsonString();
                    if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                    {
                        return (Kind.Integer, 0);
                    }
                    if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                    {
                        return (Kind.BigInteger, 0);
                    }
                    return (Kind.Double, 0);
                case JsonValueKind.Null:
                    return (Kind.None, 0);
                default:
                    var s = json.ToString();
                    return (Kind.Text, s.Length);
            }
        }

        // numbers widen, anything else mixed is text
        static private Kind Combine(Kind a, Kind b)
        {
            if (a == Kind.None || a == b)
            {
                return b == Kind.None ? a : b;
            }
            if (b == Kind.None)
            {
                return a;
            }
            var numbers = new[] { Kind.Integer, Kind.BigInteger, Kind.Double };
            return numbers.Contains(a) && numbers.Contains(b) ? (Kind)Math.Max((int)a, (int)b) : Kind.Text;
        }

        public JsonObject ToSchema(string name, int itemSrs)
        {
            if (_geometries.Count == 0)
            {
                throw new PipeException("None of the first features has a geometry, so the geometry type of the new file is unknown; set Schema (Advanced)");
            }
            var geometryType = _geometries.Count == 1 ? _geometries.First()
                : _geometries.SetEquals(["point", "multipoint"]) ? "multipoint"
                : throw new PipeException($"The features have different geometry types ({string.Join(", ", _geometries.Order())}); a file takes one per feature class. Split them first, e.g. with Switch on $json.geometry.type");

            var fields = new JsonArray();
            foreach (var field in _fields)
            {
                var kind = field.Hint is { } hint && field.Kind is Kind.None or Kind.Text or Kind.Integer or Kind.BigInteger or Kind.Double ? hint : field.Kind;
                var json = new JsonObject
                {
                    ["name"] = field.Name,
                    ["type"] = kind switch
                    {
                        Kind.Boolean => "boolean",
                        Kind.Integer => "integer",
                        Kind.BigInteger => "bigInteger",
                        Kind.Double => "double",
                        Kind.Date => "date",
                        _ => "text"
                    }
                };
                if (kind is Kind.Text or Kind.None)
                {
                    json["size"] = Math.Max(field.Length, More ? UnseenTextSize : 1);
                }
                fields.Add(json);
            }

            return new JsonObject
            {
                ["name"] = name,
                ["geometryType"] = geometryType,
                ["srs"] = _srs ?? (itemSrs > 0 ? itemSrs : null),
                ["fields"] = fields
            };
        }
    }
}

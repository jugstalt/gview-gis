using gView.DataSources.Files;
using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using gView.Framework.Geometry;
using Path = System.IO.Path;

namespace gView.DataSources.Kml;

/// <summary>
/// KML and KMZ files (ADR 0012): the placemarks as the classes <c>points</c>, <c>lines</c> and <c>polygons</c>, a
/// placemark with a mixed <c>MultiGeometry</c> in each class it has parts of. Fields <c>name</c>, <c>description</c>,
/// <c>folder</c> and the extended data, typed by its <c>Schema</c> or by the values. Always EPSG:4326.
/// </summary>
public sealed class KmlFileFormat : IFileFormat
{
    public const string NameField = "name";
    public const string DescriptionField = "description";
    public const string FolderField = "folder";

    public const string Points = "points";
    public const string Lines = "lines";
    public const string Polygons = "polygons";

    static private readonly string[] _fixedFields = [NameField, DescriptionField, FolderField];

    public static KmlFileFormat Instance { get; } = new();

    public IReadOnlyList<string> Extensions { get; } = [".kml", ".kmz"];

    public ISpatialReference? TargetSpatialReference(IGeometryDef geometryDef) => FileSpatialReferences.FromEpsg(4326);

    public FileScan Scan(string path, FileConnection connection, CancellationToken cancellationToken = default)
    {
        var schemas = new Dictionary<string, IReadOnlyList<KmlSchemaField>>(StringComparer.Ordinal);
        var guess = new FieldGuess();
        var skipped = new Dictionary<string, int>(StringComparer.Ordinal);
        var classes = new Dictionary<string, Accumulator>
        {
            [Points] = new(), [Lines] = new(), [Polygons] = new()
        };
        var count = 0;

        using var stream = KmlReader.Open(path);
        foreach (var placemark in KmlReader.Read(stream, (id, fields) => schemas[id] = fields))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (++count <= FieldGuess.MaxSamples)
            {
                foreach (var (name, value) in placemark.Data)
                {
                    guess.Add(name, value);
                }
            }
            foreach (var kind in placemark.Skipped)
            {
                skipped[kind] = skipped.GetValueOrDefault(kind) + 1;
            }
            if (placemark.Points.Count > 0)
            {
                classes[Points].Add(placemark.Points.Count > 1, placemark.Points.Select(p => p.Envelope));
            }
            if (placemark.Lines.Count > 0)
            {
                classes[Lines].Add(false, placemark.Lines.Select(l => new Polyline(l).Envelope));
            }
            if (placemark.Polygons.Count > 0)
            {
                classes[Polygons].Add(false, placemark.Polygons.Select(p => p.Envelope));
            }
        }

        var fields = Fields(guess, schemas);
        var spatialReference = FileSpatialReferences.FromEpsg(4326);
        var infos = classes.Where(c => c.Value.Count > 0)
            .Select(c => new FileClassInfo(c.Key, c.Key,
                c.Key == Points ? (c.Value.Multi ? GeometryType.Multipoint : GeometryType.Point)
                : c.Key == Lines ? GeometryType.Polyline : GeometryType.Polygon,
                spatialReference, Copy(fields), c.Value.Envelope, c.Value.Count))
            .ToList();
        return new FileScan(infos, skipped);
    }

    /// <summary>
    /// The fields: name, description and folder, then the extended data; a field of a <c>Schema</c> has its type,
    /// others are guessed from the values.
    /// </summary>
    static private FieldCollection Fields(FieldGuess guess, Dictionary<string, IReadOnlyList<KmlSchemaField>> schemas)
    {
        var fields = FileValues.BaseFields();
        fields.Add(new Field(NameField, FieldType.String, 255));
        fields.Add(new Field(DescriptionField, FieldType.String, 4000));
        fields.Add(new Field(FolderField, FieldType.String, 255));
        var typed = schemas.Values.SelectMany(s => s).GroupBy(f => f.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Type, StringComparer.Ordinal);
        foreach (var field in guess.Fields())
        {
            if (fields.FindField(field.name) is not null)
            {
                continue;
            }
            fields.Add(typed.TryGetValue(field.name, out var type) ? SchemaField(field.name, type, field) : field);
        }
        // fields of a schema that no placemark has a value for
        foreach (var (name, type) in typed.Where(t => fields.FindField(t.Key) is null))
        {
            fields.Add(SchemaField(name, type, null));
        }
        return fields;
    }

    static private IField SchemaField(string name, string type, IField? guessed) => type.ToLowerInvariant() switch
    {
        "int" or "short" or "ushort" => new Field(name, FieldType.integer),
        "uint" => new Field(name, FieldType.biginteger),
        "float" or "double" => new Field(name, FieldType.Double),
        "bool" => new Field(name, FieldType.boolean),
        _ => new Field(name, FieldType.String, guessed is { type: FieldType.String, size: > 0 } ? Math.Max(guessed.size, 255) : 255)
    };

    static private FieldCollection Copy(FieldCollection fields)
    {
        var copy = new FieldCollection();
        foreach (var field in fields.ToEnumerable())
        {
            copy.Add(new Field(field));
        }
        return copy;
    }

    public IEnumerable<IFeature> Read(string path, FileClassInfo featureClass, FileConnection connection)
    {
        var fields = FileValues.ValueFields(featureClass.Fields);
        using var stream = KmlReader.Open(path);
        foreach (var placemark in KmlReader.Read(stream))
        {
            IGeometry? shape = featureClass.Key switch
            {
                Points when placemark.Points.Count == 0 => null,
                Points when featureClass.GeometryType == GeometryType.Multipoint => new MultiPoint(placemark.Points),
                Points => placemark.Points[0],
                Lines when placemark.Lines.Count == 0 => null,
                Lines => new Polyline(placemark.Lines),
                Polygons when placemark.Polygons.Count == 0 => null,
                Polygons => Union(placemark.Polygons),
                _ => null
            };
            if (shape is null)
            {
                continue;
            }

            var data = placemark.Data.ToDictionary(d => d.Key, d => d.Value, StringComparer.Ordinal);
            var feature = new Feature { Shape = shape };
            foreach (var field in fields)
            {
                var text = field.name switch
                {
                    NameField => placemark.Name,
                    DescriptionField => placemark.Description,
                    FolderField => placemark.Folder,
                    _ => data.GetValueOrDefault(field.name)
                };
                feature.Fields.Add(new FieldValue(field.name, FileValues.Parse(text, field.type)));
            }
            yield return feature;
        }
    }

    static private IPolygon Union(List<IPolygon> polygons)
    {
        if (polygons.Count == 1)
        {
            return polygons[0];
        }
        var polygon = new Polygon();
        foreach (var part in polygons)
        {
            for (var i = 0; i < part.RingCount; i++)
            {
                polygon.AddRing(part[i]);
            }
        }
        return polygon;
    }

    public IFileClassWriter CreateWriter(string folder, string name, IGeometryDef geometryDef, IFieldCollection fields)
        => new KmlWriter(Path.Combine(folder, name + ".kml"), name, fields);

    /// <summary>The fields of a definition a KML has a place for of its own: name, description, folder.</summary>
    internal static bool IsFixed(string field) => _fixedFields.Contains(field, StringComparer.OrdinalIgnoreCase);

    private sealed class Accumulator
    {
        public int Count { get; private set; }

        public bool Multi { get; private set; }

        public IEnvelope? Envelope { get; private set; }

        public void Add(bool multi, IEnumerable<IEnvelope?> envelopes)
        {
            Count++;
            Multi |= multi;
            foreach (var envelope in envelopes.OfType<IEnvelope>())
            {
                if (Envelope is null)
                {
                    Envelope = new Envelope(envelope);
                }
                else
                {
                    Envelope.Union(envelope);
                }
            }
        }
    }
}

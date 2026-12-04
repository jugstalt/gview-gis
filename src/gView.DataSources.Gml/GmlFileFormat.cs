using gView.DataSources.Files;
using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using gView.Framework.Geometry;
using System.Xml;
using Path = System.IO.Path;

namespace gView.DataSources.Gml;

/// <summary>
/// GML files (ADR 0012): read streaming, GML 2.1 to 3.2, several feature types per file; the field types come from the
/// schema if there is one, else from the first 1,000 features. Written as GML 3.2 (simple features, level 0) with its schema.
/// </summary>
public sealed class GmlFileFormat : IFileFormat
{
    public const string IdField = "gml_id";

    public static GmlFileFormat Instance { get; } = new();

    public IReadOnlyList<string> Extensions { get; } = [".gml", ".xml"];

    public IEnumerable<string> FilesOf(string folder, string name)
        => [Path.Combine(folder, name + ".gml"), Path.Combine(folder, name + ".xsd")];

    public FileScan Scan(string path, FileConnection connection, CancellationToken cancellationToken = default)
    {
        using var stream = File.OpenRead(path);
        string? schemaLocation = null;
        var scan = ScanFeatures(GmlFeatureStream.Read(XmlReader.Create(stream, GmlFeatureStream.ReaderSettings), root => schemaLocation = root.SchemaLocation),
            () => SchemaOf(path, schemaLocation), cancellationToken);
        return scan;
    }

    static private IReadOnlyList<GmlFeatureType> SchemaOf(string path, string? schemaLocation)
    {
        try
        {
            return GmlSchema.SchemaFileOf(path, schemaLocation) is { } schema ? GmlSchema.Read(schema) : [];
        }
        catch (XmlException)
        {
            return [];   // a schema that can't be read: the values tell the types
        }
    }

    /// <summary>The feature classes of features, e.g. of a file or of a WFS answer; the schema is asked for after the root element.</summary>
    public static FileScan ScanFeatures(IEnumerable<GmlFeature> features, Func<IReadOnlyList<GmlFeatureType>> schema, CancellationToken cancellationToken = default)
    {
        var classes = new Dictionary<string, Accumulator>(StringComparer.Ordinal);
        var order = new List<string>();
        var skipped = new Dictionary<string, int>(StringComparer.Ordinal);
        var srs = new GmlSrsCache();
        IReadOnlyList<GmlFeatureType>? types = null;

        foreach (var feature in features)
        {
            cancellationToken.ThrowIfCancellationRequested();
            types ??= schema();
            if (!classes.TryGetValue(feature.Key, out var accumulator))
            {
                classes[feature.Key] = accumulator = new Accumulator(feature, types.FirstOrDefault(t => t.Key == feature.Key)
                                                                               ?? types.FirstOrDefault(t => t.Name == feature.TypeName));
                order.Add(feature.Key);
            }
            accumulator.Add(feature, srs, skipped);
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var infos = order.Select(key => classes[key].ToInfo(names.Add(classes[key].Name) ? classes[key].Name : $"{classes[key].Name}_{names.Count}", srs)).ToList();
        return new FileScan(infos, skipped);
    }

    public IEnumerable<IFeature> Read(string path, FileClassInfo featureClass, FileConnection connection)
    {
        using var stream = File.OpenRead(path);
        foreach (var feature in ReadFeatures(GmlFeatureStream.Read(XmlReader.Create(stream, GmlFeatureStream.ReaderSettings)), featureClass))
        {
            yield return feature;
        }
    }

    /// <summary>
    /// The features of one class as gView features; a geometry that can't be read leaves the feature without one.
    /// The key <c>*</c> takes every feature, e.g. of a WFS answer for one feature type.
    /// </summary>
    public static IEnumerable<IFeature> ReadFeatures(IEnumerable<GmlFeature> features, FileClassInfo featureClass)
    {
        var srs = new GmlSrsCache();
        var fields = FileValues.ValueFields(featureClass.Fields);
        foreach (var gml in features)
        {
            if (featureClass.Key != "*" && gml.Key != featureClass.Key)
            {
                continue;
            }
            var values = gml.Properties().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
            var feature = new Feature();
            foreach (var field in fields)
            {
                feature.Fields.Add(new FieldValue(field.name, field.name == IdField
                    ? gml.Id
                    : values.TryGetValue(field.name, out var text) ? FileValues.Parse(text, field.type) : null));
            }
            try
            {
                feature.Shape = gml.Geometry(srs);
            }
            catch (FormatException)
            {
                feature.Shape = null!;
            }
            yield return feature;
        }
    }

    public IFileClassWriter CreateWriter(string folder, string name, IGeometryDef geometryDef, IFieldCollection fields)
        => new GmlWriter(folder, name, geometryDef, fields);

    /// <summary>What a scan learns about one feature type.</summary>
    private sealed class Accumulator
    {
        private readonly GmlFeatureType? _schema;
        private readonly FieldGuess _guess = new();
        private readonly HashSet<string> _kinds = new(StringComparer.Ordinal);
        private IEnvelope? _envelope;
        private string? _srsName;
        private bool _hasIds;
        private int _count;

        public Accumulator(GmlFeature first, GmlFeatureType? schema)
        {
            Key = first.Key;
            Name = first.TypeName;
            _schema = schema;
        }

        public string Key { get; }

        public string Name { get; }

        public void Add(GmlFeature feature, GmlSrsCache srs, Dictionary<string, int> skipped)
        {
            _count++;
            _hasIds |= feature.Id is not null;
            if (_schema is null && _count <= FieldGuess.MaxSamples)
            {
                foreach (var (name, value) in feature.Properties())
                {
                    _guess.Add(name, value);
                }
            }

            if (feature.GeometryProperty() is not { } property)
            {
                return;
            }
            _srsName ??= feature.SrsName(property.Geometry);
            try
            {
                var geometry = GmlGeometryReaderOf(feature, srs);
                if (geometry is null)
                {
                    return;
                }
                _kinds.Add(geometry switch
                {
                    IPoint => "point",
                    IMultiPoint => "multipoint",
                    IPolyline => "line",
                    IPolygon => "polygon",
                    _ => "other"
                });
                if (geometry.Envelope is { } envelope)
                {
                    if (_envelope is null)
                    {
                        _envelope = new Envelope(envelope);
                    }
                    else
                    {
                        _envelope.Union(envelope);
                    }
                }
            }
            catch (FormatException ex)
            {
                skipped[ex.Message] = skipped.GetValueOrDefault(ex.Message) + 1;
            }
        }

        static private IGeometry? GmlGeometryReaderOf(GmlFeature feature, GmlSrsCache srs) => feature.Geometry(srs);

        public FileClassInfo ToInfo(string name, GmlSrsCache srs)
        {
            var fields = FileValues.BaseFields();
            if (_hasIds)
            {
                fields.Add(new Field(IdField, FieldType.String, 255));
            }
            foreach (var field in _schema?.Fields ?? _guess.Fields())
            {
                if (fields.FindField(field.name) is null)
                {
                    fields.Add(field);
                }
            }

            var geometryType = _schema is { GeometryProperty: not null, GeometryType: not GeometryType.Unknown } ? _schema.GeometryType
                : _kinds.Count == 0 ? GeometryType.Unknown
                : _kinds.SetEquals(["point"]) ? GeometryType.Point
                : _kinds.IsSubsetOf(["point", "multipoint"]) ? GeometryType.Multipoint
                : _kinds.SetEquals(["line"]) ? GeometryType.Polyline
                : _kinds.SetEquals(["polygon"]) ? GeometryType.Polygon
                : GeometryType.Aggregate;
            return new FileClassInfo(name, Key, geometryType, srs.SpatialReference(_srsName), fields, _envelope, _count);
        }
    }
}

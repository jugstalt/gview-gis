using gView.DataSources.Files;
using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using gView.Framework.Geometry;
using Path = System.IO.Path;

namespace gView.DataSources.Dxf;

/// <summary>
/// DXF files (ADR 0012): the model space as the classes <c>points</c>, <c>lines</c>, <c>polygons</c>, <c>texts</c>
/// and <c>inserts</c>, each with layer, color, linetype and handle. A DXF has no srs: it comes from <c>srs=</c> of the
/// connection. Written as ASCII R2000.
/// </summary>
public sealed class DxfFileFormat : IFileFormat
{
    static private readonly string[] _order = [DxfReader.Points, DxfReader.Lines, DxfReader.Polygons, DxfReader.Texts, DxfReader.Inserts];

    public static DxfFileFormat Instance { get; } = new();

    public IReadOnlyList<string> Extensions { get; } = [".dxf"];

    public FileScan Scan(string path, FileConnection connection, CancellationToken cancellationToken = default)
    {
        var skipped = new Dictionary<string, int>(StringComparer.Ordinal);
        var classes = new Dictionary<string, Accumulator>(StringComparer.Ordinal);
        var tags = new List<string>();
        foreach (var entity in DxfReader.Read(DxfTokenizer.Read(path), skipped))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!classes.TryGetValue(entity.Class, out var accumulator))
            {
                classes[entity.Class] = accumulator = new Accumulator();
            }
            accumulator.Add(entity.Geometry.Envelope);
            foreach (var tag in entity.AttributeTags.Where(t => !tags.Contains(t)))
            {
                tags.Add(tag);
            }
        }

        var infos = _order.Where(classes.ContainsKey)
            .Select(name => new FileClassInfo(name, name, GeometryTypeOf(name), connection.SpatialReference, Fields(name, tags),
                classes[name].Envelope, classes[name].Count))
            .ToList();
        return new FileScan(infos, skipped);
    }

    static private GeometryType GeometryTypeOf(string @class) => @class switch
    {
        DxfReader.Lines => GeometryType.Polyline,
        DxfReader.Polygons => GeometryType.Polygon,
        _ => GeometryType.Point
    };

    static private FieldCollection Fields(string @class, List<string> tags)
    {
        var fields = FileValues.BaseFields();
        fields.Add(new Field(DxfReader.LayerField, FieldType.String, 255));
        fields.Add(new Field(DxfReader.ColorField, FieldType.integer));
        fields.Add(new Field(DxfReader.LinetypeField, FieldType.String, 255));
        fields.Add(new Field(DxfReader.HandleField, FieldType.String, 16));
        if (@class == DxfReader.Texts)
        {
            fields.Add(new Field(DxfReader.TextField, FieldType.String, 4000));
            fields.Add(new Field(DxfReader.HeightField, FieldType.Double));
            fields.Add(new Field(DxfReader.RotationField, FieldType.Double));
        }
        else if (@class == DxfReader.Inserts)
        {
            fields.Add(new Field(DxfReader.BlockField, FieldType.String, 255));
            fields.Add(new Field(DxfReader.RotationField, FieldType.Double));
            fields.Add(new Field(DxfReader.ScaleXField, FieldType.Double));
            fields.Add(new Field(DxfReader.ScaleYField, FieldType.Double));
            foreach (var tag in tags.Where(t => fields.FindField(t) is null))
            {
                fields.Add(new Field(tag, FieldType.String, 255));
            }
        }
        return fields;
    }

    public IEnumerable<IFeature> Read(string path, FileClassInfo featureClass, FileConnection connection)
    {
        var fields = FileValues.ValueFields(featureClass.Fields);
        foreach (var entity in DxfReader.Read(DxfTokenizer.Read(path)))
        {
            if (entity.Class != featureClass.Key)
            {
                continue;
            }
            var feature = new Feature { Shape = entity.Geometry };
            foreach (var field in fields)
            {
                feature.Fields.Add(new FieldValue(field.name, entity.Values.GetValueOrDefault(field.name)));
            }
            yield return feature;
        }
    }

    public IFileClassWriter CreateWriter(string folder, string name, IGeometryDef geometryDef, IFieldCollection fields)
        => new DxfWriter(Path.Combine(folder, name + ".dxf"), name, fields);

    private sealed class Accumulator
    {
        public int Count { get; private set; }

        public IEnvelope? Envelope { get; private set; }

        public void Add(IEnvelope? envelope)
        {
            Count++;
            if (envelope is null)
            {
                return;
            }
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

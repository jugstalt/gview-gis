using gView.DataSources.Files;
using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using System.Globalization;
using System.Text;
using System.Xml;

namespace gView.DataSources.Kml;

/// <summary>
/// Writes a KML 2.2 document: one <c>Schema</c> for the fields, each feature a placemark with its values as
/// <c>SimpleData</c>. The fields <c>name</c> and <c>description</c> become those of the placemark, <c>folder</c> its
/// folders (a path with <c>/</c> nests them). Coordinates are written as they come, which is EPSG:4326.
/// </summary>
internal sealed class KmlWriter : IFileClassWriter
{
    public const string Namespace = "http://www.opengis.net/kml/2.2";

    private readonly XmlWriter _writer;
    private readonly string _schemaId;
    private readonly IReadOnlyList<IField> _fields;
    private readonly string? _nameField, _descriptionField, _folderField;
    private readonly List<string> _folders = new();
    private bool _closed;

    public KmlWriter(string path, string name, IFieldCollection fields)
    {
        Path = path;
        var values = FileValues.ValueFields(fields);
        _nameField = values.FirstOrDefault(f => f.name.Equals(KmlFileFormat.NameField, StringComparison.OrdinalIgnoreCase))?.name;
        _descriptionField = values.FirstOrDefault(f => f.name.Equals(KmlFileFormat.DescriptionField, StringComparison.OrdinalIgnoreCase))?.name;
        _folderField = values.FirstOrDefault(f => f.name.Equals(KmlFileFormat.FolderField, StringComparison.OrdinalIgnoreCase))?.name;
        _fields = values.Where(f => !KmlFileFormat.IsFixed(f.name)).ToList();
        _schemaId = XmlConvert.EncodeName(name);

        _writer = XmlWriter.Create(path, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true });
        _writer.WriteStartDocument();
        _writer.WriteStartElement("kml", Namespace);
        _writer.WriteStartElement("Document", Namespace);
        _writer.WriteElementString("name", Namespace, name);
        if (_fields.Count > 0)
        {
            _writer.WriteStartElement("Schema", Namespace);
            _writer.WriteAttributeString("name", name);
            _writer.WriteAttributeString("id", _schemaId);
            foreach (var field in _fields)
            {
                _writer.WriteStartElement("SimpleField", Namespace);
                _writer.WriteAttributeString("type", SchemaType(field.type));
                _writer.WriteAttributeString("name", field.name);
                _writer.WriteEndElement();
            }
            _writer.WriteEndElement();
        }
    }

    public string Path { get; }

    public void Write(IFeature feature)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        EnterFolder(_folderField is null ? null : FileValues.Format(feature[_folderField]));

        _writer.WriteStartElement("Placemark", Namespace);
        if (_nameField is not null && FileValues.Format(feature[_nameField]) is { } name)
        {
            _writer.WriteElementString("name", Namespace, name);
        }
        if (_descriptionField is not null && FileValues.Format(feature[_descriptionField]) is { } description)
        {
            _writer.WriteElementString("description", Namespace, description);
        }
        if (_fields.Count > 0)
        {
            _writer.WriteStartElement("ExtendedData", Namespace);
            _writer.WriteStartElement("SchemaData", Namespace);
            _writer.WriteAttributeString("schemaUrl", "#" + _schemaId);
            foreach (var field in _fields)
            {
                if (FileValues.Format(feature[field.name]) is { } value)
                {
                    _writer.WriteStartElement("SimpleData", Namespace);
                    _writer.WriteAttributeString("name", field.name);
                    _writer.WriteString(value);
                    _writer.WriteEndElement();
                }
            }
            _writer.WriteEndElement();
            _writer.WriteEndElement();
        }
        if (feature.Shape is { } shape)
        {
            WriteGeometry(shape);
        }
        _writer.WriteEndElement();
    }

    /// <summary>Closes the folders the feature isn't in and opens those it is in; features of one folder should come together.</summary>
    private void EnterFolder(string? folder)
    {
        var path = string.IsNullOrWhiteSpace(folder) ? [] : folder.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var common = 0;
        while (common < _folders.Count && common < path.Length && _folders[common] == path[common])
        {
            common++;
        }
        while (_folders.Count > common)
        {
            _writer.WriteEndElement();
            _folders.RemoveAt(_folders.Count - 1);
        }
        foreach (var name in path.Skip(common))
        {
            _writer.WriteStartElement("Folder", Namespace);
            _writer.WriteElementString("name", Namespace, name);
            _folders.Add(name);
        }
    }

    private void WriteGeometry(IGeometry geometry)
    {
        switch (geometry)
        {
            case IPoint point:
                _writer.WriteStartElement("Point", Namespace);
                WriteCoordinates([point]);
                _writer.WriteEndElement();
                break;
            case IMultiPoint multiPoint:
                WriteMulti(Enumerable.Range(0, multiPoint.PointCount).Select(i => (IGeometry)multiPoint[i]).ToList());
                break;
            case IPolyline polyline:
                {
                    var paths = Enumerable.Range(0, polyline.PathCount).Select(i => polyline[i]).Where(p => p.PointCount >= 2).ToList();
                    if (paths.Count == 1)
                    {
                        WriteLineString(paths[0]);
                    }
                    else if (paths.Count > 1)
                    {
                        _writer.WriteStartElement("MultiGeometry", Namespace);
                        paths.ForEach(WriteLineString);
                        _writer.WriteEndElement();
                    }
                    break;
                }
            case IPolygon polygon:
                {
                    var outers = polygon.OuterRings().ToList();
                    if (outers.Count > 1)
                    {
                        _writer.WriteStartElement("MultiGeometry", Namespace);
                    }
                    foreach (var outer in outers)
                    {
                        _writer.WriteStartElement("Polygon", Namespace);
                        WriteBoundary("outerBoundaryIs", outer);
                        foreach (var hole in polygon.InnerRings(outer))
                        {
                            WriteBoundary("innerBoundaryIs", hole);
                        }
                        _writer.WriteEndElement();
                    }
                    if (outers.Count > 1)
                    {
                        _writer.WriteEndElement();
                    }
                    break;
                }
            case IAggregateGeometry aggregate:
                WriteMulti(Enumerable.Range(0, aggregate.GeometryCount).Select(i => aggregate[i]).ToList());
                break;
        }
    }

    private void WriteMulti(List<IGeometry> parts)
    {
        _writer.WriteStartElement("MultiGeometry", Namespace);
        parts.ForEach(WriteGeometry);
        _writer.WriteEndElement();
    }

    private void WriteLineString(IPath path)
    {
        _writer.WriteStartElement("LineString", Namespace);
        WriteCoordinates(Enumerable.Range(0, path.PointCount).Select(i => path[i]));
        _writer.WriteEndElement();
    }

    private void WriteBoundary(string boundary, IRing ring)
    {
        _writer.WriteStartElement(boundary, Namespace);
        _writer.WriteStartElement("LinearRing", Namespace);
        var points = Enumerable.Range(0, ring.PointCount).Select(i => ring[i]).ToList();
        if (points.Count > 0 && (points[0].X != points[^1].X || points[0].Y != points[^1].Y))
        {
            points.Add(points[0]);   // KML rings are closed
        }
        WriteCoordinates(points);
        _writer.WriteEndElement();
        _writer.WriteEndElement();
    }

    private void WriteCoordinates(IEnumerable<IPoint> points)
        => _writer.WriteElementString("coordinates", Namespace,
            string.Join(" ", points.Select(p => $"{p.X.ToString("R", CultureInfo.InvariantCulture)},{p.Y.ToString("R", CultureInfo.InvariantCulture)}")));

    static private string SchemaType(FieldType type) => type switch
    {
        FieldType.integer or FieldType.smallinteger => "int",
        FieldType.Double or FieldType.Float => "double",
        FieldType.boolean => "bool",
        _ => "string"   // big integers and dates too: KML has no type for them
    };

    public void Close()
    {
        if (_closed)
        {
            return;
        }
        _closed = true;
        while (_folders.Count > 0)
        {
            _writer.WriteEndElement();
            _folders.RemoveAt(_folders.Count - 1);
        }
        _writer.WriteEndElement();
        _writer.WriteEndElement();
        _writer.WriteEndDocument();
        _writer.Dispose();
    }

    public void Dispose() => Close();
}

using gView.DataSources.Files;
using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.OGC.GML;
using gView.Interoperability.Extensions.Features;
using System.Globalization;
using System.Text;
using System.Xml;

namespace gView.DataSources.Gml;

/// <summary>
/// Writes a new GML 3.2 file (simple features profile, level 0) feature by feature: a <c>wfs:FeatureCollection</c> with
/// <c>wfs:member</c>, as the WFS 2.0 of gView answers, and its application schema next to it. The srsName is the URN of
/// the EPSG code, with the axis order of the authority (ADR 0005). The numbers of the collection are written on Close.
/// </summary>
internal sealed class GmlWriter : IFileClassWriter
{
    public const string WfsNamespace = "http://www.opengis.net/wfs/2.0";
    public const string TargetNamespacePrefix = "http://www.gview.de/gml/";
    private const string CountPlaceholder = "0000000000";

    private readonly string _name, _elementName, _schemaPath;
    private readonly IReadOnlyList<IField> _fields;
    private readonly GeometryType _geometryType;
    private readonly string? _srsName;
    private readonly bool _swapAxes;
    private readonly FileStream _stream;
    private readonly XmlWriter _writer;
    private readonly GmlGeometryWriter _geometryWriter;
    private int _count;
    private bool _closed;

    public GmlWriter(string folder, string name, IGeometryDef geometryDef, IFieldCollection fields)
    {
        _name = name;
        _elementName = XmlConvert.EncodeLocalName(name);
        _fields = FileValues.ValueFields(fields).Where(f => f.name != GmlFileFormat.IdField).ToList();
        _geometryType = geometryDef.GeometryType;
        Path = System.IO.Path.Combine(folder, name + ".gml");
        _schemaPath = System.IO.Path.Combine(folder, name + ".xsd");

        if (FileSpatialReferences.Epsg(geometryDef.SpatialReference) is { } epsg)
        {
            var crs = CrsReference.FromEpsg(epsg, CrsNotation.Urn);
            _srsName = crs.Name;
            _swapAxes = crs.HasNorthingFirst(geometryDef.SpatialReference);
        }

        WriteSchema();

        _stream = new FileStream(Path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        _writer = XmlWriter.Create(_stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true });
        _writer.WriteStartDocument();
        _writer.WriteStartElement("wfs", "FeatureCollection", WfsNamespace);
        _writer.WriteAttributeString("xmlns", "gml", null, GmlGeometryWriter.Gml32Namespace);
        _writer.WriteAttributeString("xmlns", "gv", null, TargetNamespace);
        _writer.WriteAttributeString("xmlns", "xsi", null, "http://www.w3.org/2001/XMLSchema-instance");
        _writer.WriteAttributeString("xsi", "schemaLocation", "http://www.w3.org/2001/XMLSchema-instance",
            $"{TargetNamespace} {System.IO.Path.GetFileName(_schemaPath)} {WfsNamespace} http://schemas.opengis.net/wfs/2.0/wfs.xsd");
        _writer.WriteAttributeString("timeStamp", DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
        _writer.WriteAttributeString("numberMatched", CountPlaceholder);
        _writer.WriteAttributeString("numberReturned", CountPlaceholder);
        _geometryWriter = new GmlGeometryWriter(_writer, GmlFormat.Gml32, _swapAxes);
    }

    public string Path { get; }

    private string TargetNamespace => TargetNamespacePrefix + Uri.EscapeDataString(_name);

    public void Write(IFeature feature)
    {
        if (_closed)
        {
            throw new InvalidOperationException($"The GML file of '{_name}' is written already");
        }
        _count++;
        _writer.WriteStartElement("wfs", "member", WfsNamespace);
        _writer.WriteStartElement("gv", _elementName, TargetNamespace);
        var id = $"{_elementName}.{_count.ToString(CultureInfo.InvariantCulture)}";
        _writer.WriteAttributeString("gml", "id", GmlGeometryWriter.Gml32Namespace, id);

        if (feature.Shape is not null)
        {
            _writer.WriteStartElement("gv", "geometry", TargetNamespace);
            if (!_geometryWriter.WriteGeometry(feature.Shape, _srsName, $"{id}.g"))
            {
                _writer.WriteAttributeString("xsi", "nil", "http://www.w3.org/2001/XMLSchema-instance", "true");
            }
            _writer.WriteEndElement();
        }
        foreach (var field in _fields)
        {
            var value = feature[field.name];
            var text = value is DateTime date ? XmlConvert.ToString(date, XmlDateTimeSerializationMode.RoundtripKind) : FileValues.Format(value);
            if (text is not null)
            {
                _writer.WriteElementString("gv", XmlConvert.EncodeLocalName(field.name), TargetNamespace, text);
            }
        }

        _writer.WriteEndElement();
        _writer.WriteEndElement();
    }

    public void Close()
    {
        if (_closed)
        {
            return;
        }
        _closed = true;
        _writer.WriteEndElement();
        _writer.WriteEndDocument();
        _writer.Flush();

        // the numbers are known only now: they replace the placeholders of the same length in the root element
        var count = _count.ToString(CountPlaceholder, CultureInfo.InvariantCulture);
        var head = new byte[Math.Min(_stream.Length, 8192)];
        _stream.Position = 0;
        _stream.ReadExactly(head);
        var text = Encoding.ASCII.GetString(head);
        foreach (var attribute in new[] { "numberMatched", "numberReturned" })
        {
            var index = text.IndexOf($"{attribute}=\"{CountPlaceholder}\"", StringComparison.Ordinal);
            if (index >= 0)
            {
                _stream.Position = index + attribute.Length + 2;
                _stream.Write(Encoding.ASCII.GetBytes(count));
            }
        }
        _stream.Flush();
    }

    public void Dispose()
    {
        _writer.Dispose();
        _stream.Dispose();
    }

    private void WriteSchema()
    {
        const string xs = "http://www.w3.org/2001/XMLSchema";
        using var writer = XmlWriter.Create(_schemaPath, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true });
        writer.WriteStartDocument();
        writer.WriteStartElement("xs", "schema", xs);
        writer.WriteAttributeString("xmlns", "gml", null, GmlGeometryWriter.Gml32Namespace);
        writer.WriteAttributeString("xmlns", "gv", null, TargetNamespace);
        writer.WriteAttributeString("targetNamespace", TargetNamespace);
        writer.WriteAttributeString("elementFormDefault", "qualified");
        writer.WriteAttributeString("version", "1.0");

        writer.WriteStartElement("xs", "import", xs);
        writer.WriteAttributeString("namespace", GmlGeometryWriter.Gml32Namespace);
        writer.WriteAttributeString("schemaLocation", "http://schemas.opengis.net/gml/3.2.1/gml.xsd");
        writer.WriteEndElement();

        writer.WriteStartElement("xs", "element", xs);
        writer.WriteAttributeString("name", _elementName);
        writer.WriteAttributeString("type", $"gv:{_elementName}Type");
        writer.WriteAttributeString("substitutionGroup", "gml:AbstractFeature");
        writer.WriteEndElement();

        writer.WriteStartElement("xs", "complexType", xs);
        writer.WriteAttributeString("name", $"{_elementName}Type");
        writer.WriteStartElement("xs", "complexContent", xs);
        writer.WriteStartElement("xs", "extension", xs);
        writer.WriteAttributeString("base", "gml:AbstractFeatureType");
        writer.WriteStartElement("xs", "sequence", xs);

        writer.WriteStartElement("xs", "element", xs);
        writer.WriteAttributeString("name", "geometry");
        writer.WriteAttributeString("type", $"gml:{GmlGeometryWriter.PropertyTypeName(_geometryType, GmlFormat.Gml32)}");
        writer.WriteAttributeString("minOccurs", "0");
        writer.WriteAttributeString("nillable", "true");
        writer.WriteEndElement();

        foreach (var field in _fields)
        {
            writer.WriteStartElement("xs", "element", xs);
            writer.WriteAttributeString("name", XmlConvert.EncodeLocalName(field.name));
            writer.WriteAttributeString("type", field.type switch
            {
                FieldType.integer or FieldType.smallinteger or FieldType.ID => "xs:int",
                FieldType.biginteger => "xs:long",
                FieldType.Double or FieldType.Float => "xs:double",
                FieldType.boolean => "xs:boolean",
                FieldType.Date => "xs:dateTime",
                _ => "xs:string"
            });
            writer.WriteAttributeString("minOccurs", "0");
            writer.WriteEndElement();
        }

        writer.WriteEndElement();   // sequence
        writer.WriteEndElement();   // extension
        writer.WriteEndElement();   // complexContent
        writer.WriteEndElement();   // complexType
        writer.WriteEndElement();   // schema
        writer.WriteEndDocument();
    }
}

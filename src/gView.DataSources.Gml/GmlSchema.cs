using gView.DataSources.Files;
using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using System.Xml;

namespace gView.DataSources.Gml;

/// <summary>A feature type of an application schema: its fields and its geometry.</summary>
public sealed record GmlFeatureType(string NamespaceUri, string Name, IReadOnlyList<IField> Fields, string? GeometryProperty, GeometryType GeometryType)
{
    public string Key => $"{NamespaceUri}|{Name}";
}

/// <summary>
/// Reads the feature types of an application schema (<c>.xsd</c>, or the answer of DescribeFeatureType): the elements
/// of each feature type with their XML Schema types, and the first GML geometry property. Includes and imports are not
/// followed: remote schemas are never fetched.
/// </summary>
public static class GmlSchema
{
    private const string Xs = "http://www.w3.org/2001/XMLSchema";

    public static IReadOnlyList<GmlFeatureType> Read(string path)
    {
        using var reader = XmlReader.Create(path, GmlFeatureStream.ReaderSettings);
        var document = new XmlDocument();
        document.Load(reader);
        return Read(document);
    }

    public static IReadOnlyList<GmlFeatureType> Read(XmlDocument document)
    {
        var schemas = document.DocumentElement?.LocalName == "schema"
            ? [document.DocumentElement]
            // DescribeFeatureType of several namespaces may come as several schemas in one document
            : document.GetElementsByTagName("schema", Xs).OfType<XmlElement>().ToList();

        var types = new List<GmlFeatureType>();
        foreach (var schema in schemas)
        {
            var targetNamespace = schema.GetAttribute("targetNamespace");
            var complexTypes = schema.ChildNodes.OfType<XmlElement>()
                .Where(e => e.LocalName == "complexType" && e.NamespaceURI == Xs && e.GetAttribute("name").Length > 0)
                .ToDictionary(e => e.GetAttribute("name"), StringComparer.Ordinal);

            foreach (var element in schema.ChildNodes.OfType<XmlElement>().Where(e => e.LocalName == "element" && e.NamespaceURI == Xs))
            {
                var name = element.GetAttribute("name");
                if (name.Length == 0)
                {
                    continue;
                }
                var complexType = element.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => e.LocalName == "complexType")
                                  ?? (complexTypes.TryGetValue(LocalName(element.GetAttribute("type")), out var named) ? named : null);
                if (complexType is null || !IsFeatureType(element, complexType))
                {
                    continue;
                }

                var fields = new List<IField>();
                string? geometryProperty = null;
                var geometryType = GeometryType.Unknown;
                foreach (var property in complexType.GetElementsByTagName("element", Xs).OfType<XmlElement>())
                {
                    var propertyName = property.GetAttribute("name");
                    if (propertyName.Length == 0)
                    {
                        continue;
                    }
                    var type = property.GetAttribute("type");
                    if (type.Length == 0)
                    {
                        type = property.GetElementsByTagName("restriction", Xs).OfType<XmlElement>().FirstOrDefault()?.GetAttribute("base") ?? "";
                    }
                    if (GeometryTypeOf(property, type) is { } geometry)
                    {
                        if (geometryProperty is null)
                        {
                            geometryProperty = propertyName;
                            geometryType = geometry;
                        }
                        continue;
                    }
                    fields.Add(FieldOf(propertyName, property, LocalName(type)));
                }
                types.Add(new GmlFeatureType(targetNamespace, name, fields, geometryProperty, geometryType));
            }
        }
        return types;
    }

    static private bool IsFeatureType(XmlElement element, XmlElement complexType)
        => element.GetAttribute("substitutionGroup") is { Length: > 0 } group && LocalName(group) is "_Feature" or "AbstractFeature"
           || complexType.GetElementsByTagName("extension", Xs).OfType<XmlElement>()
               .Any(e => LocalName(e.GetAttribute("base")) is "AbstractFeatureType");

    static private GeometryType? GeometryTypeOf(XmlElement property, string type)
    {
        var name = LocalName(type);
        if (!name.EndsWith("PropertyType", StringComparison.Ordinal) || !IsGmlPrefix(property, type))
        {
            return null;
        }
        return name[..^"PropertyType".Length] switch
        {
            "Point" => GeometryType.Point,
            "MultiPoint" => GeometryType.Multipoint,
            "LineString" or "Curve" or "MultiLineString" or "MultiCurve" => GeometryType.Polyline,
            "Polygon" or "Surface" or "MultiPolygon" or "MultiSurface" => GeometryType.Polygon,
            "Geometry" or "MultiGeometry" or "GeometryCollection" => GeometryType.Unknown,
            _ => null
        };
    }

    static private bool IsGmlPrefix(XmlElement context, string qualifiedName)
    {
        var colon = qualifiedName.IndexOf(':');
        var ns = colon > 0 ? context.GetNamespaceOfPrefix(qualifiedName[..colon]) : context.GetNamespaceOfPrefix("");
        return GmlFeatureStream.IsGmlNamespace(ns);
    }

    static private IField FieldOf(string name, XmlElement property, string type)
    {
        var maxLength = property.GetElementsByTagName("maxLength", Xs).OfType<XmlElement>().FirstOrDefault()?.GetAttribute("value");
        var length = int.TryParse(maxLength, out var l) && l > 0 ? l : 255;
        return type switch
        {
            "int" or "short" or "byte" or "unsignedShort" or "unsignedByte" => new Field(name, FieldType.integer),
            "integer" or "long" or "unsignedInt" or "unsignedLong" or "nonNegativeInteger" or "positiveInteger" or "negativeInteger" or "nonPositiveInteger"
                => new Field(name, FieldType.biginteger),
            "double" or "decimal" or "float" => new Field(name, FieldType.Double),
            "boolean" => new Field(name, FieldType.boolean),
            "date" or "dateTime" => new Field(name, FieldType.Date),
            _ => new Field(name, FieldType.String, length)
        };
    }

    static private string LocalName(string qualifiedName)
        => qualifiedName.IndexOf(':') is var colon and > 0 ? qualifiedName[(colon + 1)..] : qualifiedName;

    /// <summary>The schema of a GML file: named by <c>xsi:schemaLocation</c> next to it, or a <c>.xsd</c> of the same name; null if none.</summary>
    public static string? SchemaFileOf(string gmlPath, string? schemaLocation)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(gmlPath))!;
        var parts = (schemaLocation ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (var i = 1; i < parts.Length; i += 2)
        {
            var location = parts[i];
            if (location.Contains("://", StringComparison.Ordinal) && !location.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                continue;   // remote schemas are never fetched
            }
            var local = Path.Combine(folder, Path.GetFileName(location.Split('?')[0]));
            if (File.Exists(local))
            {
                return local;
            }
        }
        var sameName = Path.ChangeExtension(gmlPath, ".xsd");
        return File.Exists(sameName) ? sameName : null;
    }
}

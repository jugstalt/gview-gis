using gView.DataSources.Files;
using gView.Framework.Core.Geometry;
using gView.Framework.OGC.GML;
using gView.Interoperability.Extensions.Features;
using System.Xml;

namespace gView.DataSources.Gml;

/// <summary>
/// The features of a GML document one by one, read with an <see cref="XmlReader"/>: a feature at a time is parsed, so
/// memory stays the same for any size. Members of <c>wfs:FeatureCollection</c> (<c>gml:featureMember</c>,
/// <c>gml:featureMembers</c>, <c>wfs:member</c>) and of <c>gml:FeatureCollection</c>, of GML 2.1, 3.1 and 3.2.
/// </summary>
public static class GmlFeatureStream
{
    /// <summary>Safe settings: no DTD, no external resources.</summary>
    public static XmlReaderSettings ReaderSettings => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreWhitespace = true,
        IgnoreProcessingInstructions = true,
        CloseInput = true
    };

    public static bool IsGmlNamespace(string? ns)
        => ns is not null && (ns == GmlGeometryWriter.Gml2Namespace || ns.StartsWith(GmlGeometryWriter.Gml2Namespace + "/", StringComparison.Ordinal));

    /// <summary>The features of the document; <paramref name="root"/> gets the root element before the first one.</summary>
    public static IEnumerable<GmlFeature> Read(XmlReader reader, Action<GmlRoot>? root = null)
    {
        var info = new GmlRoot();
        while (reader.NodeType != XmlNodeType.Element && reader.Read()) { }
        if (reader.NodeType != XmlNodeType.Element)
        {
            yield break;
        }

        info.LocalName = reader.LocalName;
        info.NamespaceUri = reader.NamespaceURI;
        info.SchemaLocation = reader.GetAttribute("schemaLocation", "http://www.w3.org/2001/XMLSchema-instance");
        info.NumberMatched = reader.GetAttribute("numberMatched");
        info.NumberReturned = reader.GetAttribute("numberReturned") ?? reader.GetAttribute("numberOfFeatures");
        if (info.LocalName is "ExceptionReport" or "ServiceExceptionReport")
        {
            var document = new XmlDocument();
            document.Load(reader.ReadSubtree());
            throw new GmlServiceException(document.DocumentElement?.InnerText.Trim() is { Length: > 0 } text ? text : "The server answered with an exception");
        }
        root?.Invoke(info);

        if (reader.IsEmptyElement)
        {
            yield break;
        }
        var rootDepth = reader.Depth;
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.Depth == rootDepth)
            {
                yield break;
            }
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != rootDepth + 1)
            {
                continue;
            }

            switch (reader.LocalName)
            {
                case "boundedBy" when IsGmlNamespace(reader.NamespaceURI):
                    {
                        var document = new XmlDocument();
                        document.Load(reader.ReadSubtree());
                        info.SrsName ??= (document.DocumentElement?.FirstChild as XmlElement)?.GetAttribute("srsName") is { Length: > 0 } srsName ? srsName : null;
                        break;
                    }
                case "featureMember":
                case "featureMembers":
                case "member":
                    if (reader.IsEmptyElement)
                    {
                        break;
                    }
                    var memberDepth = reader.Depth;
                    while (reader.Read() && !(reader.NodeType == XmlNodeType.EndElement && reader.Depth == memberDepth))
                    {
                        if (reader.NodeType == XmlNodeType.Element && reader.Depth == memberDepth + 1)
                        {
                            var document = new XmlDocument();
                            document.Load(reader.ReadSubtree());
                            if (document.DocumentElement is { } feature)
                            {
                                yield return new GmlFeature(feature, info.SrsName);
                            }
                        }
                    }
                    break;
                default:
                    // a feature right in the collection, as some writers do
                    if (!IsGmlNamespace(reader.NamespaceURI) && reader.LocalName is not ("additionalObjects" or "truncatedResponse"))
                    {
                        var document = new XmlDocument();
                        document.Load(reader.ReadSubtree());
                        if (document.DocumentElement is { } feature)
                        {
                            yield return new GmlFeature(feature, info.SrsName);
                        }
                    }
                    break;
            }
        }
    }
}

/// <summary>The root element of a GML document.</summary>
public sealed class GmlRoot
{
    public string LocalName { get; set; } = "";
    public string NamespaceUri { get; set; } = "";
    public string? SchemaLocation { get; set; }
    public string? NumberMatched { get; set; }
    public string? NumberReturned { get; set; }

    /// <summary>The srsName of the <c>gml:boundedBy</c> of the collection, for geometries without one.</summary>
    public string? SrsName { get; set; }
}

/// <summary>An exception report of a WFS instead of features.</summary>
public sealed class GmlServiceException(string message) : Exception(message);

/// <summary>One feature element of a GML document.</summary>
public sealed class GmlFeature(XmlElement element, string? collectionSrsName)
{
    public XmlElement Element { get; } = element;

    /// <summary>Namespace and local name: what tells the feature types apart.</summary>
    public string Key => $"{Element.NamespaceURI}|{Element.LocalName}";

    public string TypeName => Element.LocalName;

    /// <summary>gml:id (GML 3) or fid (GML 2), null if there is none.</summary>
    public string? Id
        => Element.Attributes.OfType<XmlAttribute>().FirstOrDefault(a => a.LocalName == "id" && GmlFeatureStream.IsGmlNamespace(a.NamespaceURI))?.Value
           ?? (Element.GetAttribute("fid") is { Length: > 0 } fid ? fid : null);

    /// <summary>
    /// The properties: name and text, null for <c>xsi:nil</c>. A property without text takes its <c>xlink:href</c>, one
    /// with child elements their text. GML properties (boundedBy, name, …) and the geometry are not among them.
    /// </summary>
    public IEnumerable<(string Name, string? Value)> Properties()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in Element.ChildNodes.OfType<XmlElement>())
        {
            if (GmlFeatureStream.IsGmlNamespace(property.NamespaceURI) || IsGeometryProperty(property) || !seen.Add(property.LocalName))
            {
                continue;
            }
            if (property.GetAttribute("nil", "http://www.w3.org/2001/XMLSchema-instance") is "true" or "1")
            {
                yield return (property.LocalName, null);
                continue;
            }
            var text = property.HasChildNodes && property.ChildNodes.OfType<XmlElement>().Any()
                ? string.Join(" ", property.InnerText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                : property.InnerText;
            if (text.Length == 0 && property.GetAttribute("href", "http://www.w3.org/1999/xlink") is { Length: > 0 } href)
            {
                text = href;
            }
            yield return (property.LocalName, text);
        }
    }

    /// <summary>The first geometry property: its name and geometry element, null if there is none.</summary>
    public (string Name, XmlElement Geometry)? GeometryProperty()
    {
        foreach (var property in Element.ChildNodes.OfType<XmlElement>())
        {
            if (!GmlFeatureStream.IsGmlNamespace(property.NamespaceURI) && IsGeometryProperty(property))
            {
                return (property.LocalName, property.ChildNodes.OfType<XmlElement>().First());
            }
        }
        return null;
    }

    /// <summary>The srsName of the geometry, or of the collection.</summary>
    public string? SrsName(XmlElement geometry)
        => GmlGeometryReader.SrsName(geometry) ?? collectionSrsName;

    /// <summary>The geometry in x/y order: the axis order follows the notation of the srsName (ADR 0005).</summary>
    /// <exception cref="FormatException">The geometry can't be read, e.g. arcs</exception>
    public IGeometry? Geometry(GmlSrsCache srs)
        => GeometryProperty() is { } property
            ? GmlGeometryReader.Read(property.Geometry, srs.SwapAxes(SrsName(property.Geometry)))
            : null;

    static private bool IsGeometryProperty(XmlElement property)
        => property.ChildNodes.OfType<XmlElement>().FirstOrDefault() is { } child && GmlFeatureStream.IsGmlNamespace(child.NamespaceURI)
           && child.LocalName is not ("Envelope" or "Box" or "TimeInstant" or "TimePeriod");
}

/// <summary>Spatial references and axis order by srsName, looked up once per name.</summary>
public sealed class GmlSrsCache
{
    private readonly Dictionary<string, (ISpatialReference? SpatialReference, bool Swap)> _cache = new(StringComparer.Ordinal);

    public ISpatialReference? SpatialReference(string? srsName) => Lookup(srsName).SpatialReference;

    public bool SwapAxes(string? srsName) => Lookup(srsName).Swap;

    public static int? Epsg(string? srsName) => CrsReference.TryParse(srsName, out var crs) ? crs.EpsgCode : null;

    private (ISpatialReference? SpatialReference, bool Swap) Lookup(string? srsName)
    {
        if (string.IsNullOrWhiteSpace(srsName))
        {
            return (null, false);
        }
        if (!_cache.TryGetValue(srsName, out var entry))
        {
            if (CrsReference.TryParse(srsName, out var crs))
            {
                var spatialReference = FileSpatialReferences.FromEpsg(crs.EpsgCode);
                entry = (spatialReference, crs.Notation is CrsNotation.Urn or CrsNotation.Uri && crs.HasNorthingFirst(spatialReference));
            }
            _cache[srsName] = entry;
        }
        return entry;
    }
}

using System.Globalization;
using System.Xml;

namespace gView.DataSources.Gml.Wfs;

/// <summary>A feature type as the capabilities list it.</summary>
/// <param name="Name">The name as the server writes it, e.g. <c>topp:states</c></param>
/// <param name="Wgs84Box">minx, miny, maxx, maxy in longitude/latitude, null if not given</param>
public sealed record WfsFeatureType(string Name, string? NamespaceUri, string Title, int? Srs, double[]? Wgs84Box)
{
    /// <summary>The name without prefix.</summary>
    public string LocalName => Name.IndexOf(':') is var colon and > 0 ? Name[(colon + 1)..] : Name;
}

/// <summary>What the client needs of the capabilities of a WFS 1.0.0, 1.1.0 or 2.0.0.</summary>
public sealed class WfsCapabilities
{
    public WfsClientVersion Version { get; private init; }

    public IReadOnlyList<WfsFeatureType> FeatureTypes { get; private init; } = [];

    /// <summary>The URL of GetFeature, null for the URL of the capabilities.</summary>
    public string? GetFeatureUrl { get; private init; }

    public string? DescribeFeatureTypeUrl { get; private init; }

    /// <summary>WFS 2.0 with <c>ImplementsResultPaging</c>: features come in pages of <c>count</c> with <c>startIndex</c>.</summary>
    public bool Paging { get; private init; }

    /// <summary>The <c>CountDefault</c> of the server: the most features of one answer, null if not given.</summary>
    public int? CountDefault { get; private init; }

    public string VersionText => Version switch
    {
        WfsClientVersion.V100 => "1.0.0",
        WfsClientVersion.V110 => "1.1.0",
        _ => "2.0.0"
    };

    public static WfsClientVersion ParseVersion(string? version) => version?.Trim() switch
    {
        "1.0.0" or "1.0" => WfsClientVersion.V100,
        "1.1.0" or "1.1" => WfsClientVersion.V110,
        "2.0.0" or "2.0.2" or "2.0" => WfsClientVersion.V200,
        _ => throw new NotSupportedException($"The WFS speaks version {version}, the client 2.0.0, 1.1.0 and 1.0.0")
    };

    public static WfsCapabilities Parse(XmlDocument document)
    {
        var root = document.DocumentElement ?? throw new FormatException("The capabilities are empty");
        if (root.LocalName != "WFS_Capabilities")
        {
            throw new FormatException($"The answer is no WFS capabilities but {root.LocalName}");
        }
        var version = ParseVersion(root.GetAttribute("version"));

        var types = new List<WfsFeatureType>();
        foreach (var featureType in Descendants(root, "FeatureType").Where(e => e.ParentNode is XmlElement { LocalName: "FeatureTypeList" }))
        {
            var name = Child(featureType, "Name")?.InnerText.Trim() ?? "";
            if (name.Length == 0)
            {
                continue;
            }
            var prefix = name.IndexOf(':') is var colon and > 0 ? name[..colon] : null;
            var ns = prefix is null ? null : Child(featureType, "Name")!.GetNamespaceOfPrefix(prefix);
            var srs = (Child(featureType, "DefaultCRS") ?? Child(featureType, "DefaultSRS") ?? Child(featureType, "SRS"))?.InnerText;
            types.Add(new WfsFeatureType(name, string.IsNullOrEmpty(ns) ? null : ns, Child(featureType, "Title")?.InnerText.Trim() ?? name,
                GmlSrsCache.Epsg(srs?.Trim()), Box(featureType)));
        }

        var operations = Descendants(root, "Operation").ToList();
        var getFeature = operations.FirstOrDefault(o => o.GetAttribute("name") == "GetFeature");
        var describe = operations.FirstOrDefault(o => o.GetAttribute("name") == "DescribeFeatureType");
        var constraints = Descendants(root, "Constraint").ToList();

        return new WfsCapabilities
        {
            Version = version,
            FeatureTypes = types,
            GetFeatureUrl = GetUrl(getFeature) ?? GetUrl10(root, "GetFeature"),
            DescribeFeatureTypeUrl = GetUrl(describe) ?? GetUrl10(root, "DescribeFeatureType"),
            Paging = version == WfsClientVersion.V200 && IsTrue(Constraint(constraints, "ImplementsResultPaging")),
            CountDefault = int.TryParse(Constraint(constraints, "CountDefault"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) && count > 0 ? count : null
        };
    }

    static private string? Constraint(List<XmlElement> constraints, string name)
        => constraints.FirstOrDefault(c => c.GetAttribute("name") == name) is { } constraint
            ? (Child(constraint, "DefaultValue") ?? Descendants(constraint, "Value").FirstOrDefault())?.InnerText.Trim()
            : null;

    static private bool IsTrue(string? value) => value?.Equals("true", StringComparison.OrdinalIgnoreCase) == true;

    static private string? GetUrl(XmlElement? operation)
        => operation is null ? null
            : Descendants(operation, "Get").FirstOrDefault()?.GetAttribute("href", "http://www.w3.org/1999/xlink") is { Length: > 0 } href ? href : null;

    // WFS 1.0.0: Capability/Request/GetFeature/DCPType/HTTP/Get/@onlineResource
    static private string? GetUrl10(XmlElement root, string request)
        => Descendants(root, request).SelectMany(r => Descendants(r, "Get")).FirstOrDefault()?.GetAttribute("onlineResource") is { Length: > 0 } url ? url : null;

    static private double[]? Box(XmlElement featureType)
    {
        if (Child(featureType, "WGS84BoundingBox") is { } box
            && Child(box, "LowerCorner")?.InnerText is { } lower && Child(box, "UpperCorner")?.InnerText is { } upper)
        {
            var values = $"{lower} {upper}".Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Number).ToArray();
            return values.Length == 4 && values.All(v => v.HasValue) ? values.Select(v => v!.Value).ToArray() : null;
        }
        if (Child(featureType, "LatLongBoundingBox") is { } latLong)
        {
            var values = new[] { "minx", "miny", "maxx", "maxy" }.Select(a => Number(latLong.GetAttribute(a))).ToArray();
            return values.All(v => v.HasValue) ? values.Select(v => v!.Value).ToArray() : null;
        }
        return null;
    }

    static private double? Number(string text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;

    static private XmlElement? Child(XmlElement element, string localName)
        => element.ChildNodes.OfType<XmlElement>().FirstOrDefault(e => e.LocalName == localName);

    static private IEnumerable<XmlElement> Descendants(XmlElement element, string localName)
        => element.GetElementsByTagName("*").OfType<XmlElement>().Where(e => e.LocalName == localName);
}

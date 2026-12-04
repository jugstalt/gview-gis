using gView.Framework.Core.Geometry;
using gView.Framework.Geometry;
using GeoPath = gView.Framework.Geometry.Path;
using Path = System.IO.Path;
using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;

namespace gView.DataSources.Kml;

/// <summary>A field of a KML <c>Schema</c>: its name and type as written, e.g. <c>int</c>.</summary>
public sealed record KmlSchemaField(string Name, string Type);

/// <summary>A placemark: its name, description, folder path and extended data, and its geometry split by kind.</summary>
public sealed class KmlPlacemark
{
    public string? Name { get; init; }

    public string? Description { get; init; }

    /// <summary>The names of the folders around it, joined with <c>/</c>; null outside folders.</summary>
    public string? Folder { get; init; }

    /// <summary><c>SimpleData</c> and <c>Data</c> values by name, in the order they come.</summary>
    public List<KeyValuePair<string, string?>> Data { get; } = new();

    public List<IPoint> Points { get; } = new();

    public List<IPath> Lines { get; } = new();

    public List<IPolygon> Polygons { get; } = new();

    /// <summary>Geometries the reader doesn't take, e.g. <c>Model</c> or <c>gx:Track</c>.</summary>
    public List<string> Skipped { get; } = new();
}

/// <summary>
/// Reads the placemarks of a KML document one by one, with the folders around them and the schemas before them.
/// Coordinates are longitude, latitude (and height, which is dropped).
/// </summary>
public static class KmlReader
{
    public static XmlReaderSettings ReaderSettings { get; } = new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        IgnoreWhitespace = true
    };

    /// <summary>Opens a .kml, or the <c>doc.kml</c> (else the first .kml) of a .kmz.</summary>
    public static Stream Open(string path)
    {
        if (!path.EndsWith(".kmz", StringComparison.OrdinalIgnoreCase))
        {
            return File.OpenRead(path);
        }
        var archive = ZipFile.OpenRead(path);
        try
        {
            var entry = archive.Entries.FirstOrDefault(e => e.FullName.Equals("doc.kml", StringComparison.OrdinalIgnoreCase))
                        ?? archive.Entries.Where(e => e.FullName.EndsWith(".kml", StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.FullName.Count(c => c == '/')).FirstOrDefault()
                        ?? throw new FormatException($"The KMZ {Path.GetFileName(path)} has no .kml");
            return new ArchiveStream(archive, entry.Open());
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    /// <summary>The placemarks of a KML; <paramref name="schema"/> hears each <c>Schema</c> as it comes.</summary>
    public static IEnumerable<KmlPlacemark> Read(Stream stream, Action<string, IReadOnlyList<KmlSchemaField>>? schema = null)
    {
        using var reader = XmlReader.Create(stream, ReaderSettings);
        var folders = new List<(int Depth, string? Name)>();
        while (!reader.EOF)
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
                continue;
            }
            while (folders.Count > 0 && folders[^1].Depth >= reader.Depth)
            {
                folders.RemoveAt(folders.Count - 1);
            }

            switch (reader.LocalName)
            {
                case "Folder":
                    {
                        var depth = reader.Depth;
                        folders.Add((depth, null));
                        reader.Read();
                        // the name of a folder comes before its content, if at all
                        while (reader.NodeType != XmlNodeType.Element && reader.NodeType != XmlNodeType.EndElement && !reader.EOF)
                        {
                            reader.Read();
                        }
                        if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "name" && reader.Depth == depth + 1)
                        {
                            folders[^1] = (depth, reader.ReadElementContentAsString().Trim());
                        }
                        break;
                    }
                case "Schema":
                    {
                        var element = (XElement)XNode.ReadFrom(reader);
                        var id = (string?)element.Attribute("id") ?? (string?)element.Attribute("name") ?? "";
                        schema?.Invoke(id, element.Elements().Where(e => e.Name.LocalName == "SimpleField")
                            .Select(f => new KmlSchemaField((string?)f.Attribute("name") ?? "", ((string?)f.Attribute("type") ?? "string").Trim()))
                            .Where(f => f.Name.Length > 0).ToList());
                        break;
                    }
                case "Placemark":
                    {
                        var element = (XElement)XNode.ReadFrom(reader);
                        var names = folders.Where(f => !string.IsNullOrEmpty(f.Name)).Select(f => f.Name!).ToList();
                        yield return Placemark(element, names.Count == 0 ? null : string.Join("/", names));
                        break;
                    }
                case "Style" or "StyleMap" or "NetworkLinkControl" or "GroundOverlay" or "ScreenOverlay" or "PhotoOverlay" or "NetworkLink":
                    reader.Skip();
                    break;
                default:
                    reader.Read();
                    break;
            }
        }
    }

    static private KmlPlacemark Placemark(XElement element, string? folder)
    {
        var placemark = new KmlPlacemark
        {
            Name = Child(element, "name")?.Value.Trim(),
            Description = Child(element, "description")?.Value,
            Folder = folder
        };
        if (Child(element, "ExtendedData") is { } extended)
        {
            foreach (var data in extended.Descendants())
            {
                if (data.Name.LocalName == "SimpleData" && (string?)data.Attribute("name") is { Length: > 0 } simpleName)
                {
                    Add(placemark.Data, simpleName, data.Value);
                }
                else if (data.Name.LocalName == "Data" && (string?)data.Attribute("name") is { Length: > 0 } dataName)
                {
                    Add(placemark.Data, dataName, Child(data, "value")?.Value);
                }
            }
        }
        foreach (var geometry in element.Elements())
        {
            AddGeometry(placemark, geometry);
        }
        return placemark;
    }

    static private void Add(List<KeyValuePair<string, string?>> data, string name, string? value)
    {
        if (!data.Any(d => d.Key == name))
        {
            data.Add(new(name, value));
        }
    }

    static private void AddGeometry(KmlPlacemark placemark, XElement element)
    {
        switch (element.Name.LocalName)
        {
            case "Point":
                if (Coordinates(element).FirstOrDefault() is { } point)
                {
                    placemark.Points.Add(point);
                }
                break;
            case "LineString":
            case "LinearRing":
                {
                    var points = Coordinates(element);
                    if (points.Count >= 2)
                    {
                        placemark.Lines.Add(new GeoPath(points));
                    }
                    break;
                }
            case "Polygon":
                {
                    var outer = Rings(element, "outerBoundaryIs").FirstOrDefault();
                    if (outer is null)
                    {
                        break;
                    }
                    var polygon = new Polygon(new Ring(outer));
                    foreach (var hole in Rings(element, "innerBoundaryIs"))
                    {
                        polygon.AddRing(new Hole(hole));
                    }
                    placemark.Polygons.Add(polygon);
                    break;
                }
            case "MultiGeometry":
                foreach (var part in element.Elements())
                {
                    AddGeometry(placemark, part);
                }
                break;
            case "Model":
            case "Track":
            case "MultiTrack":
                placemark.Skipped.Add(element.Name.LocalName);
                break;
        }
    }

    static private IEnumerable<List<IPoint>> Rings(XElement polygon, string boundary)
        => polygon.Elements().Where(e => e.Name.LocalName == boundary)
            .SelectMany(b => b.Elements().Where(e => e.Name.LocalName == "LinearRing"))
            .Select(Coordinates).Where(points => points.Count >= 3);

    static private List<IPoint> Coordinates(XElement element)
    {
        var points = new List<IPoint>();
        var text = Child(element, "coordinates")?.Value;
        if (string.IsNullOrWhiteSpace(text))
        {
            return points;
        }
        foreach (var tuple in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var values = tuple.Split(',');
            if (values.Length >= 2
                && double.TryParse(values[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                && double.TryParse(values[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
            {
                points.Add(new Point(x, y));
            }
            else
            {
                throw new FormatException($"KML coordinates that aren't longitude,latitude: {tuple}");
            }
        }
        return points;
    }

    static private XElement? Child(XElement element, string localName) => element.Elements().FirstOrDefault(e => e.Name.LocalName == localName);

    /// <summary>The stream of an entry that disposes the archive with it.</summary>
    private sealed class ArchiveStream(ZipArchive archive, Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                archive.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

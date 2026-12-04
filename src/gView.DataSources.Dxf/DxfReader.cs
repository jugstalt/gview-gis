using gView.Framework.Core.Geometry;
using gView.Framework.Geometry;
using GeoPath = gView.Framework.Geometry.Path;

namespace gView.DataSources.Dxf;

/// <summary>An entity of the model space as a feature: its class, geometry and values by field name.</summary>
public sealed class DxfEntity
{
    public required string Class { get; init; }

    public required IGeometry Geometry { get; init; }

    public Dictionary<string, object?> Values { get; } = new(StringComparer.Ordinal);

    /// <summary>The tags of the attributes of an INSERT, in their order.</summary>
    public List<string> AttributeTags { get; } = new();
}

/// <summary>
/// Reads the entities of the model space of an ASCII DXF (ADR 0012): POINT, LINE, LWPOLYLINE, POLYLINE (2D and 3D,
/// bulges densified), CIRCLE, ARC, ELLIPSE (densified to 0.5 % of the radius), TEXT, MTEXT and INSERT with its
/// attributes. Paper space and other entities are skipped and counted. Z is dropped; an extrusion of (0, 0, -1) mirrors x.
/// </summary>
public static class DxfReader
{
    public const string Points = "points";
    public const string Lines = "lines";
    public const string Polygons = "polygons";
    public const string Texts = "texts";
    public const string Inserts = "inserts";

    public const string LayerField = "layer";
    public const string ColorField = "color";
    public const string LinetypeField = "linetype";
    public const string HandleField = "handle";
    public const string TextField = "text";
    public const string HeightField = "height";
    public const string RotationField = "rotation";
    public const string BlockField = "block";
    public const string ScaleXField = "scale_x";
    public const string ScaleYField = "scale_y";

    /// <summary>The largest angle of one chord: its distance from the arc is at most 0.5 % of the radius.</summary>
    static private readonly double MaxStep = 2 * Math.Acos(0.995);

    private sealed record Layer(int Color, string Linetype);

    /// <summary>The entities of the model space; <paramref name="skipped"/> counts what is left out, by kind.</summary>
    public static IEnumerable<DxfEntity> Read(IEnumerable<DxfGroup> groups, Dictionary<string, int>? skipped = null)
    {
        var layers = new Dictionary<string, Layer>(StringComparer.OrdinalIgnoreCase);
        using var enumerator = new GroupReader(groups.GetEnumerator());
        string? section = null;

        while (enumerator.Next() is { } group)
        {
            if (group.Code != 0)
            {
                if (group.Code == 2 && section == "")
                {
                    section = group.Value.Trim();
                }
                continue;
            }
            var type = group.Value.Trim();
            switch (type)
            {
                case "SECTION":
                    section = "";
                    continue;
                case "ENDSEC":
                    section = null;
                    continue;
                case "EOF":
                    yield break;
            }

            if (section == "TABLES" && type == "LAYER")
            {
                var record = enumerator.ReadEntity();
                if (record.FirstOrDefault(g => g.Code == 2) is { Value: { } name } && record.Any(g => g.Code == 2))
                {
                    var color = record.FirstOrDefault(g => g.Code == 62) is { Code: 62 } c ? Math.Abs(c.Integer) : 7;
                    var linetype = record.FirstOrDefault(g => g.Code == 6) is { Code: 6 } l ? l.Value.Trim() : "CONTINUOUS";
                    layers[DxfTokenizer.Unescape(name.Trim())] = new Layer(color, linetype);
                }
                continue;
            }
            if (section != "ENTITIES")
            {
                continue;
            }

            var entity = enumerator.ReadEntity();
            List<List<DxfGroup>>? children = null;
            if (type == "POLYLINE" || (type == "INSERT" && Integer(entity, 66) == 1))
            {
                children = new List<List<DxfGroup>>();
                while (enumerator.Peek() is { Code: 0 } next && next.Value.Trim() is "VERTEX" or "ATTRIB" or "SEQEND")
                {
                    enumerator.Next();
                    var child = enumerator.ReadEntity();
                    if (next.Value.Trim() == "SEQEND")
                    {
                        break;
                    }
                    if (next.Value.Trim() is "VERTEX" or "ATTRIB")
                    {
                        children.Add(next.Value.Trim() == "VERTEX" ? [new DxfGroup(0, "VERTEX"), .. child] : [new DxfGroup(0, "ATTRIB"), .. child]);
                    }
                }
            }

            if (Integer(entity, 67) == 1)
            {
                Count(skipped, "paper space");
                continue;
            }

            DxfEntity? result;
            try
            {
                result = Entity(type, entity, children, layers, skipped);
            }
            catch (FormatException ex)
            {
                Count(skipped, $"{type}: {ex.Message}");
                continue;
            }
            if (result is not null)
            {
                yield return result;
            }
        }
    }

    static private DxfEntity? Entity(string type, List<DxfGroup> groups, List<List<DxfGroup>>? children, Dictionary<string, Layer> layers, Dictionary<string, int>? skipped)
    {
        var mirror = Number(groups, 230, 1) < 0;   // OCS with extrusion (0, 0, -1)
        DxfEntity? entity;
        switch (type)
        {
            case "POINT":
                entity = Make(Points, new Point(X(groups, 10), Y(groups, 20)));
                break;
            case "LINE":
                entity = Make(Lines, new Polyline(new GeoPath([new Point(X(groups, 10), Y(groups, 20)), new Point(X(groups, 11), Y(groups, 21))])));
                break;
            case "LWPOLYLINE":
                {
                    var vertices = new List<(double X, double Y, double Bulge)>();
                    foreach (var group in groups)
                    {
                        if (group.Code == 10)
                        {
                            vertices.Add((group.Number, 0, 0));
                        }
                        else if (group.Code == 20 && vertices.Count > 0)
                        {
                            vertices[^1] = vertices[^1] with { Y = group.Number };
                        }
                        else if (group.Code == 42 && vertices.Count > 0)
                        {
                            vertices[^1] = vertices[^1] with { Bulge = group.Number };
                        }
                    }
                    entity = Polyline(vertices, (Integer(groups, 70) & 1) == 1, mirror);
                    break;
                }
            case "POLYLINE":
                {
                    var flags = Integer(groups, 70);
                    if ((flags & (16 | 64)) != 0)
                    {
                        Count(skipped, (flags & 64) != 0 ? "POLYLINE (polyface mesh)" : "POLYLINE (mesh)");
                        return null;
                    }
                    var is3d = (flags & 8) != 0;
                    var vertices = (children ?? [])
                        .Where(v => (Integer(v, 70) & 16) == 0)   // no frame points of a spline fit
                        .Select(v => (X: Number(v, 10, 0), Y: Number(v, 20, 0), Bulge: is3d ? 0 : Number(v, 42, 0)))
                        .ToList();
                    entity = Polyline(vertices, (flags & 1) == 1, mirror && !is3d);
                    break;
                }
            case "CIRCLE":
                {
                    var points = Arc(X(groups, 10), Y(groups, 20), Number(groups, 40, 0), 0, 2 * Math.PI, mirror);
                    points.RemoveAt(points.Count - 1);
                    entity = Make(Polygons, new Polygon(new Ring(points)));
                    break;
                }
            case "ARC":
                {
                    var start = Number(groups, 50, 0) * Math.PI / 180;
                    var end = Number(groups, 51, 360) * Math.PI / 180;
                    var sweep = end - start;
                    while (sweep <= 0)
                    {
                        sweep += 2 * Math.PI;
                    }
                    entity = Make(Lines, new Polyline(new GeoPath(Arc(X(groups, 10), Y(groups, 20), Number(groups, 40, 0), start, sweep, mirror))));
                    break;
                }
            case "ELLIPSE":
                {
                    // the center and the major axis are in WCS; the parameters run counterclockwise about the extrusion
                    var (cx, cy) = (Number(groups, 10, 0), Number(groups, 20, 0));
                    var (mx, my) = (Number(groups, 11, 0), Number(groups, 21, 0));
                    var ratio = Number(groups, 40, 1);
                    var (nx, ny) = mirror ? (my * ratio, -mx * ratio) : (-my * ratio, mx * ratio);
                    var start = Number(groups, 41, 0);
                    var end = Number(groups, 42, 2 * Math.PI);
                    var sweep = end - start;
                    while (sweep <= 0)
                    {
                        sweep += 2 * Math.PI;
                    }
                    var full = Math.Abs(sweep - 2 * Math.PI) < 1e-9;
                    var steps = Math.Max(full ? 8 : 1, (int)Math.Ceiling(sweep / MaxStep));
                    var points = Enumerable.Range(0, steps + 1)
                        .Select(i => start + sweep * i / steps)
                        .Select(t => (IPoint)new Point(cx + Math.Cos(t) * mx + Math.Sin(t) * nx, cy + Math.Cos(t) * my + Math.Sin(t) * ny))
                        .ToList();
                    if (full)
                    {
                        points.RemoveAt(points.Count - 1);
                        entity = Make(Polygons, new Polygon(new Ring(points)));
                    }
                    else
                    {
                        entity = Make(Lines, new Polyline(new GeoPath(points)));
                    }
                    break;
                }
            case "TEXT":
                {
                    var aligned = (Integer(groups, 72) != 0 || Integer(groups, 73) != 0) && groups.Any(g => g.Code == 11);
                    entity = Make(Texts, aligned ? new Point(X(groups, 11, mirror), Y(groups, 21)) : new Point(X(groups, 10, mirror), Y(groups, 20)));
                    entity.Values[TextField] = DxfTokenizer.Unescape(Text(groups, 1));
                    entity.Values[HeightField] = Number(groups, 40, 0);
                    entity.Values[RotationField] = Number(groups, 50, 0);
                    break;
                }
            case "MTEXT":
                {
                    // the insertion point is in WCS; the direction, if given, tells the rotation
                    entity = Make(Texts, new Point(Number(groups, 10, 0), Number(groups, 20, 0)));
                    var text = string.Concat(groups.Where(g => g.Code == 3).Select(g => g.Value)) + Text(groups, 1);
                    entity.Values[TextField] = DxfTokenizer.PlainMText(text);
                    entity.Values[HeightField] = Number(groups, 40, 0);
                    entity.Values[RotationField] = groups.Any(g => g.Code == 11)
                        ? Math.Atan2(Number(groups, 21, 0), Number(groups, 11, 1)) * 180 / Math.PI
                        : Number(groups, 50, 0);
                    break;
                }
            case "INSERT":
                {
                    entity = Make(Inserts, new Point(X(groups, 10, mirror), Y(groups, 20)));
                    entity.Values[BlockField] = DxfTokenizer.Unescape(Text(groups, 2).Trim());
                    entity.Values[RotationField] = Number(groups, 50, 0);
                    entity.Values[ScaleXField] = Number(groups, 41, 1);
                    entity.Values[ScaleYField] = Number(groups, 42, 1);
                    foreach (var attribute in children ?? [])
                    {
                        var tag = DxfTokenizer.Unescape(Text(attribute, 2).Trim());
                        if (tag.Length > 0 && !entity.AttributeTags.Contains(tag))
                        {
                            entity.AttributeTags.Add(tag);
                            entity.Values[tag] = DxfTokenizer.Unescape(Text(attribute, 1));
                        }
                    }
                    break;
                }
            case "VERTEX" or "SEQEND" or "ATTRIB":
                return null;
            default:
                Count(skipped, type);
                return null;
        }

        if (entity is null)
        {
            return null;
        }
        var layerName = DxfTokenizer.Unescape(Text(groups, 8, "0").Trim());
        var layer = layers.GetValueOrDefault(layerName) ?? new Layer(7, "CONTINUOUS");
        var color = groups.FirstOrDefault(g => g.Code == 62) is { Code: 62 } c ? c.Integer : 256;
        var linetype = Text(groups, 6, "BYLAYER").Trim();
        entity.Values[LayerField] = layerName;
        entity.Values[ColorField] = color == 256 ? layer.Color : Math.Abs(color);
        entity.Values[LinetypeField] = linetype.Equals("BYLAYER", StringComparison.OrdinalIgnoreCase) ? layer.Linetype : linetype;
        entity.Values[HandleField] = groups.FirstOrDefault(g => g.Code == 5) is { Code: 5 } handle ? handle.Value.Trim() : null;
        return entity;
    }

    static private DxfEntity Make(string @class, IGeometry geometry) => new() { Class = @class, Geometry = geometry };

    /// <summary>A polyline with bulges as arcs: open as line, closed as polygon (a closed one with less than three points stays a line).</summary>
    static private DxfEntity? Polyline(List<(double X, double Y, double Bulge)> vertices, bool closed, bool mirror)
    {
        if (vertices.Count < 2)
        {
            return null;
        }
        var points = new List<IPoint> { new Point(Mirror(vertices[0].X, mirror), vertices[0].Y) };
        var segments = closed ? vertices.Count : vertices.Count - 1;
        for (var i = 0; i < segments; i++)
        {
            var (from, to) = (vertices[i], vertices[(i + 1) % vertices.Count]);
            if (from.Bulge != 0 && (from.X != to.X || from.Y != to.Y))
            {
                points.AddRange(Bulge(from.X, from.Y, to.X, to.Y, from.Bulge).Skip(1).Select(p => (IPoint)new Point(Mirror(p.X, mirror), p.Y)));
            }
            else
            {
                points.Add(new Point(Mirror(to.X, mirror), to.Y));
            }
        }

        if (closed)
        {
            points.RemoveAt(points.Count - 1);   // the first point again
            if (points.Count >= 3)
            {
                return Make(Polygons, new Polygon(new Ring(points)));
            }
            points.Add(points[0]);
        }
        return Make(Lines, new Polyline(new GeoPath(points)));
    }

    /// <summary>The points of the arc of a bulge from (x1, y1) to (x2, y2), both ends included.</summary>
    static private IEnumerable<(double X, double Y)> Bulge(double x1, double y1, double x2, double y2, double bulge)
    {
        var angle = 4 * Math.Atan(bulge);
        var chord = Math.Atan2(y2 - y1, x2 - x1);
        var length = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
        var radius = length / (2 * Math.Sin(angle / 2));
        var direction = chord + Math.PI / 2 - angle / 2;
        var (cx, cy) = (x1 + radius * Math.Cos(direction), y1 + radius * Math.Sin(direction));
        var start = Math.Atan2(y1 - cy, x1 - cx);
        var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(angle) / MaxStep));
        var r = Math.Abs(radius);
        for (var i = 0; i <= steps; i++)
        {
            yield return i == 0 ? (x1, y1) : i == steps ? (x2, y2)
                : (cx + r * Math.Cos(start + angle * i / steps), cy + r * Math.Sin(start + angle * i / steps));
        }
    }

    /// <summary>The points of an arc in the OCS, counterclockwise from <paramref name="start"/> by <paramref name="sweep"/>.</summary>
    static private List<IPoint> Arc(double cx, double cy, double radius, double start, double sweep, bool mirror)
    {
        if (radius <= 0)
        {
            throw new FormatException("an arc without radius");
        }
        var steps = Math.Max(Math.Abs(sweep - 2 * Math.PI) < 1e-9 ? 8 : 1, (int)Math.Ceiling(sweep / MaxStep));
        return Enumerable.Range(0, steps + 1)
            .Select(i => start + sweep * i / steps)
            .Select(a => (IPoint)new Point(Mirror(cx + radius * Math.Cos(a), mirror), cy + radius * Math.Sin(a)))
            .ToList();
    }

    static private double Mirror(double x, bool mirror) => mirror ? -x : x;

    static private double X(List<DxfGroup> groups, int code, bool mirror = false) => Mirror(Required(groups, code), mirror);

    static private double Y(List<DxfGroup> groups, int code) => Required(groups, code);

    static private double Required(List<DxfGroup> groups, int code)
        => groups.FirstOrDefault(g => g.Code == code) is { Code: var c } group && c == code ? group.Number
            : throw new FormatException($"no group {code}");

    static private double Number(List<DxfGroup> groups, int code, double fallback)
        => groups.FirstOrDefault(g => g.Code == code) is { Code: var c } group && c == code ? group.Number : fallback;

    static private int Integer(List<DxfGroup> groups, int code)
        => groups.FirstOrDefault(g => g.Code == code) is { Code: var c } group && c == code ? group.Integer : 0;

    static private string Text(List<DxfGroup> groups, int code, string fallback = "")
        => groups.FirstOrDefault(g => g.Code == code) is { Code: var c } group && c == code ? group.Value : fallback;

    static private void Count(Dictionary<string, int>? skipped, string kind)
    {
        if (skipped is not null)
        {
            skipped[kind] = skipped.GetValueOrDefault(kind) + 1;
        }
    }

    /// <summary>The groups one by one, with a look at the next and the groups of an entity up to the next code 0.</summary>
    private sealed class GroupReader(IEnumerator<DxfGroup> inner) : IDisposable
    {
        private DxfGroup? _peeked;

        public DxfGroup? Peek()
        {
            if (_peeked is null && inner.MoveNext())
            {
                _peeked = inner.Current;
            }
            return _peeked;
        }

        public DxfGroup? Next()
        {
            var next = Peek();
            _peeked = null;
            return next;
        }

        /// <summary>The groups after a code 0 up to the next one.</summary>
        public List<DxfGroup> ReadEntity()
        {
            var groups = new List<DxfGroup>();
            while (Peek() is { } group && group.Code != 0)
            {
                groups.Add(group);
                _peeked = null;
            }
            return groups;
        }

        public void Dispose() => inner.Dispose();
    }
}

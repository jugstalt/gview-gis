using SpatialNET;

namespace gView.Pipe.Plugins.Gis;

/// <summary>
/// Snapping and noding of the features of one input (ADR 0011): Node lines and Snap together of Spatial Aggregate, and the
/// points of Cut of Spatial Join. Built on <c>SnapTo</c>, <c>Cut</c> and <c>Substring</c> of SpatialNET.
/// </summary>
static internal class GisNoding
{
    /// <summary>How close a point must be to a line to split it when no tolerance is given: rounding, not data.</summary>
    public const double Epsilon = 1e-9;

    /// <summary>The points of a point or multipoint.</summary>
    static public IEnumerable<IPoint2D> Points(IGeometry2D geometry)
    {
        switch (geometry)
        {
            case IPoint2D point:
                yield return point;
                break;
            case IMultiPoint2D points:
                for (var i = 0; i < points.PointCount; i++)
                {
                    yield return points[i];
                }
                break;
        }
    }

    /// <summary>The lines split at every point of <paramref name="points"/> that lies on them within the tolerance.</summary>
    static public IEnumerable<IPolyline2D> SplitAtPoints(IEnumerable<IPolyline2D> lines, SpatialIndex<IPoint2D> points, double tolerance, IGeometryFactory factory)
    {
        var reach = Math.Max(tolerance, Epsilon);
        foreach (var line in lines)
        {
            var candidates = points.Query(line.Envelope().Expand(reach)).Select(p => new Coordinate(p.X, p.Y));
            foreach (var piece in SplitAt(line, candidates, reach, factory))
            {
                yield return piece;
            }
        }
    }

    /// <summary>A line split at the points that lie on it within <paramref name="reach"/>; the ends of the line don't split it.</summary>
    static public IEnumerable<IPolyline2D> SplitAt(IPolyline2D line, IEnumerable<Coordinate> points, double reach, IGeometryFactory factory)
    {
        var length = line.Length();
        var positions = new List<double>();
        foreach (var point in points)
        {
            if (line.ProjectDetailed(point) is { } projection && projection.Distance <= reach
                && projection.Position > reach && projection.Position < length - reach)
            {
                positions.Add(projection.Position);
            }
        }
        if (positions.Count == 0)
        {
            yield return line;
            yield break;
        }

        positions.Sort();
        var from = 0d;
        foreach (var position in positions.Append(length))
        {
            if (position - from > reach)
            {
                var piece = line.Substring(from, position, factory);
                if (piece.PathCount > 0)
                {
                    yield return piece;
                }
                from = position;
            }
        }
    }

    /// <summary>The start and end points of the open paths of a line.</summary>
    static public IEnumerable<Coordinate> Ends(IPolyline2D line)
    {
        for (var p = 0; p < line.PathCount; p++)
        {
            var path = line[p];
            if (path.PointCount < 2)
            {
                continue;
            }
            var first = path[0];
            var last = path[path.PointCount - 1];
            if (first.X == last.X && first.Y == last.Y)
            {
                continue;   // a closed path has no loose end
            }
            yield return new Coordinate(first.X, first.Y);
            yield return new Coordinate(last.X, last.Y);
        }
    }

    /// <summary>
    /// Node lines: each line split where another line crosses it or ends on it. With a tolerance, loose ends that stop
    /// short of another line are first moved onto it. Other geometries stay as they are.
    /// </summary>
    /// <returns>Per input geometry its pieces; one piece (itself) for what isn't split.</returns>
    static public List<List<IGeometry2D>> NodeLines(IReadOnlyList<IGeometry2D?> geometries, double tolerance, IGeometryFactory factory, CancellationToken cancellationToken)
    {
        var lines = geometries.Select((g, i) => (Index: i, Line: g as IPolyline2D)).Where(l => l.Line is not null).ToList();

        // undershoots first: each loose end onto the nearest other line within the tolerance
        var snapped = geometries.ToArray();
        if (tolerance > 0)
        {
            var original = lines.ToSpatialIndex(l => l.Line!.Envelope());
            foreach (var (index, line) in lines)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IGeometry2D moved = line!;
                foreach (var other in original.Query(line!.Envelope().Expand(tolerance)).Where(o => o.Index != index))
                {
                    if (moved.IsWithinDistance(other.Line!, tolerance))
                    {
                        moved = moved.SnapTo(other.Line!, tolerance, SnapMode.Ends, SnapEnds.Nearest, factory);
                    }
                }
                snapped[index] = moved;
            }
        }

        var current = lines.Select(l => (l.Index, Line: (IPolyline2D)snapped[l.Index]!)).ToList();
        var lineIndex = current.ToSpatialIndex(l => l.Line.Envelope());
        var ends = current.SelectMany(l => Ends(l.Line).Select(e => (l.Index, Point: e))).ToList();
        var endIndex = ends.ToSpatialIndex(e => new Envelope2D(e.Point.X, e.Point.Y, e.Point.X, e.Point.Y));
        var reach = Math.Max(tolerance > 0 ? tolerance / 1000 : 0, Epsilon);

        var result = geometries.Select(g => g is null ? new List<IGeometry2D>() : [g]).ToList();
        foreach (var (index, line) in current)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var envelope = line.Envelope();
            // where other lines cross it
            var others = lineIndex.Query(envelope).Where(o => o.Index != index && o.Line.Intersects(line)).Select(o => o.Line).ToList();
            IReadOnlyList<IPolyline2D> pieces = others.Count == 0 ? [line] : line.Cut((IPolyline2D)others.UnionAll(factory: factory), factory);
            // and where other lines end on it, which Cut may miss by a rounding
            var endsOnIt = endIndex.Query(envelope.Expand(reach)).Where(e => e.Index != index).Select(e => e.Point).ToList();
            result[index] = endsOnIt.Count == 0
                ? pieces.Cast<IGeometry2D>().ToList()
                : pieces.SelectMany(p => SplitAt(p, endsOnIt, reach, factory)).Cast<IGeometry2D>().ToList();
        }
        return result;
    }

    /// <summary>
    /// Snap together: the geometries in input order, each snapped to those before it as they are after their own snapping,
    /// so the result depends only on the order.
    /// </summary>
    static public List<IGeometry2D?> SnapTogether(IReadOnlyList<IGeometry2D?> geometries, double tolerance, SnapMode mode, SnapEnds ends,
        IGeometryFactory factory, CancellationToken cancellationToken)
    {
        var original = geometries.Select((g, i) => (Index: i, Geometry: g)).Where(g => g.Geometry is not null).ToSpatialIndex(g => g.Geometry!.Envelope());
        var result = new List<IGeometry2D?>(geometries.Count);
        for (var i = 0; i < geometries.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var geometry = geometries[i];
            if (geometry is not null)
            {
                // a geometry before it moved at most the tolerance: twice the tolerance finds all it may snap to
                foreach (var before in original.Query(geometry.Envelope().Expand(2 * tolerance)).Where(o => o.Index < i).OrderBy(o => o.Index))
                {
                    var target = result[before.Index]!;
                    if (geometry.IsWithinDistance(target, tolerance))
                    {
                        geometry = geometry.SnapTo(target, tolerance, mode, ends, factory);
                    }
                }
            }
            result.Add(geometry);
        }
        return result;
    }
}

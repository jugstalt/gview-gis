using gView.Pipe.Abstraction;
using SpatialNET;

namespace gView.Pipe.Plugins.Gis;

/// <summary>
/// The rules of Check Topology (ADR 0014): faults between the features of one input. Finds, never repairs. The issues
/// follow the order of the input, so two runs on the same data give the same result.
/// </summary>
static internal class GisTopology
{
    public const string Overlaps = "Overlaps";
    public const string Gaps = "Gaps";
    public const string Dangles = "Dangles";
    public const string Undershoots = "Undershoots";
    public const string Overshoots = "Overshoots";
    public const string MissingNodes = "MissingNodes";
    public const string OverlappingLines = "OverlappingLines";
    public const string PseudoNodes = "PseudoNodes";
    public const string Duplicates = "Duplicates";

    /// <summary>The order in which rules are listed on a feature.</summary>
    static public readonly string[] RuleOrder = [Overlaps, Gaps, Dangles, Undershoots, Overshoots, MissingNodes, OverlappingLines, PseudoNodes, Duplicates];

    /// <summary>How close two coordinates must be to count as one point when nothing else is given: rounding, not data.</summary>
    public const double Near = 1e-7;

    public sealed record Options
    {
        public bool Overlaps { get; init; }
        public bool Gaps { get; init; }
        public bool Dangles { get; init; }
        public bool Undershoots { get; init; }
        public bool Overshoots { get; init; }
        public bool MissingNodes { get; init; }
        public bool OverlappingLines { get; init; }
        public bool PseudoNodes { get; init; }
        public bool Duplicates { get; init; }
        public double Tolerance { get; init; }
        public double MinArea { get; init; }
        public double? GridSize { get; init; }
        public int MaxIssues { get; init; } = 100_000;
    }

    /// <summary>An issue: the rule, where (point, line or polygon) and the positions of the features involved, ascending.</summary>
    public sealed record Issue(string Rule, IGeometry2D Geometry, IReadOnlyList<int> Features);

    public sealed class TooManyIssuesException(int count) : Exception
    {
        public int Count { get; } = count;
    }

    static public List<Issue> Check(IReadOnlyList<IGeometry2D?> geometries, IReadOnlyList<IGeometry2D> endPoints, Options options,
        IGeometryFactory factory, CancellationToken cancellationToken)
    {
        var issues = new IssueList(options.MaxIssues);

        if (options.Overlaps || options.Gaps)
        {
            var pieces = GisOverlay.Overlay(geometries.Select(g => g as IPolygon2D).ToList(), options.Gaps, options.GridSize, factory, cancellationToken);
            foreach (var piece in pieces)
            {
                if (piece.Geometry.Area() < options.MinArea)
                {
                    continue;
                }
                if (piece.Gap)
                {
                    issues.Add(new Issue(Gaps, piece.Geometry, piece.Sources));
                }
                else if (options.Overlaps && piece.Sources.Count > 1)
                {
                    issues.Add(new Issue(Overlaps, piece.Geometry, piece.Sources));
                }
            }
        }

        var lines = geometries.Select((g, i) => (Index: i, Line: g as IPolyline2D)).Where(l => l.Line is { PathCount: > 0 }).Select(l => (l.Index, Line: l.Line!)).ToList();
        if (lines.Count > 0 && (options.Dangles || options.Undershoots || options.Overshoots || options.PseudoNodes))
        {
            Ends(lines, endPoints, options, issues, factory, cancellationToken);
        }
        if (lines.Count > 1 && (options.MissingNodes || options.OverlappingLines))
        {
            Crossings(lines, options, issues, factory, cancellationToken);
        }
        if (options.Duplicates)
        {
            DuplicateGeometries(geometries, options, issues, cancellationToken);
        }

        return issues.Sorted();
    }

    #region Ends: dangles, undershoots, overshoots, pseudo nodes

    private readonly record struct End(int Line, Coordinate Point, double Position, bool AtStart);

    static private void Ends(List<(int Index, IPolyline2D Line)> lines, IReadOnlyList<IGeometry2D> endPoints, Options options, IssueList issues,
        IGeometryFactory factory, CancellationToken cancellationToken)
    {
        var lineIndex = lines.ToSpatialIndex(l => l.Line.Envelope());
        var endPointIndex = endPoints.ToSpatialIndex(g => g.Envelope());
        var excuse = Math.Max(options.Tolerance, Near);
        var ends = lines.SelectMany(l => EndsOf(l.Index, l.Line)).ToList();
        var lineOf = lines.ToDictionary(l => l.Index, l => l.Line);

        foreach (var end in ends)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = lineOf[end.Line];
            var point = GisSpatial.Point(end.Point);
            var box = new Envelope2D(end.Point.X, end.Point.Y, end.Point.X, end.Point.Y);

            if (Touching(lineIndex, box, point, end.Line, Near).Any())
            {
                continue;
            }
            if (endPointIndex.Query(box.Expand(excuse)).Any(g => g.IsWithinDistance(point, excuse)))
            {
                continue;
            }

            if (options.Overshoots && options.Tolerance > 0 && Overshoot(line, end, lineIndex, options.Tolerance, factory) is { } overshoot)
            {
                issues.Add(new Issue(Overshoots, overshoot.Piece, Order(end.Line, overshoot.Other)));
                continue;
            }
            if (options.Undershoots && options.Tolerance > 0 && Undershoot(end, lineIndex, options.Tolerance) is { } undershoot)
            {
                var gap = factory.CreatePolyline(new ReadOnlyMemory<Coordinate>[] { new[] { end.Point, undershoot.Point } }, null);
                issues.Add(new Issue(Undershoots, gap, Order(end.Line, undershoot.Other)));
                continue;
            }
            if (options.Dangles)
            {
                issues.Add(new Issue(Dangles, point, [end.Line]));
            }
        }

        if (options.PseudoNodes)
        {
            foreach (var group in ends.GroupBy(e => (e.Point.X, e.Point.Y)))
            {
                var at = group.ToList();
                if (at.Count != 2 || at[0].Line == at[1].Line)
                {
                    continue;
                }
                var point = GisSpatial.Point(at[0].Point);
                var box = new Envelope2D(point.X, point.Y, point.X, point.Y);
                // nothing else meets there: no third line passes, no end point feature (e.g. a valve) explains the split
                if (Touching(lineIndex, box, point, -1, Near).Any(l => l != at[0].Line && l != at[1].Line)
                    || endPointIndex.Query(box.Expand(excuse)).Any(g => g.IsWithinDistance(point, excuse)))
                {
                    continue;
                }
                issues.Add(new Issue(PseudoNodes, point, Order(at[0].Line, at[1].Line)));
            }
        }
    }

    /// <summary>The loose ends of the open paths of a line, with their position along it (the paths laid end to end).</summary>
    static private IEnumerable<End> EndsOf(int index, IPolyline2D line)
    {
        var position = 0d;
        for (var p = 0; p < line.PathCount; p++)
        {
            var path = line[p];
            var length = 0d;
            for (var i = 1; i < path.PointCount; i++)
            {
                length += Math.Sqrt(Math.Pow(path[i].X - path[i - 1].X, 2) + Math.Pow(path[i].Y - path[i - 1].Y, 2));
            }
            if (path.PointCount >= 2 && (path[0].X != path[path.PointCount - 1].X || path[0].Y != path[path.PointCount - 1].Y))
            {
                yield return new End(index, new Coordinate(path[0].X, path[0].Y), position, true);
                yield return new End(index, new Coordinate(path[path.PointCount - 1].X, path[path.PointCount - 1].Y), position + length, false);
            }
            position += length;
        }
    }

    /// <summary>The other lines within <paramref name="reach"/> of the point.</summary>
    static private IEnumerable<int> Touching(SpatialIndex<(int Index, IPolyline2D Line)> index, Envelope2D box, IPoint2D point, int self, double reach)
        => index.Query(box.Expand(reach)).Where(l => l.Index != self && l.Line.IsWithinDistance(point, reach)).Select(l => l.Index);

    /// <summary>The piece of the line between its end and the last line it crosses, if that is shorter than the tolerance.</summary>
    static private (IPolyline2D Piece, int Other)? Overshoot(IPolyline2D line, End end, SpatialIndex<(int Index, IPolyline2D Line)> index,
        double tolerance, IGeometryFactory factory)
    {
        var from = end.AtStart ? end.Position : Math.Max(0, end.Position - tolerance);
        var to = end.AtStart ? Math.Min(line.Length(), end.Position + tolerance) : end.Position;
        var reach = line.Substring(from, to, factory);
        if (reach.PathCount == 0)
        {
            return null;
        }
        var others = index.Query(reach.Envelope()).Where(o => o.Index != end.Line && o.Line.Intersects(reach)).ToList();
        if (others.Count == 0)
        {
            return null;
        }
        var pieces = reach.Cut((IPolyline2D)others.Select(o => o.Line).UnionAll(factory: factory), factory);
        var endPoint = GisSpatial.Point(end.Point);
        var piece = pieces.Where(p => p.IsWithinDistance(endPoint, Near)).OrderBy(p => p.Length()).FirstOrDefault();
        if (piece is null || piece.Length() >= reach.Length() - Near || piece.Length() <= Near)
        {
            return null;
        }
        // the line it overshoots: the one at the other end of the piece
        var other = others.OrderBy(o => o.Line.Distance(GisSpatial.Point(FarEnd(piece, end.Point)))).First().Index;
        return (piece, other);
    }

    static private Coordinate FarEnd(IPolyline2D piece, Coordinate end)
    {
        var path = piece[0];
        var first = new Coordinate(path[0].X, path[0].Y);
        var last = new Coordinate(path[path.PointCount - 1].X, path[path.PointCount - 1].Y);
        return Math.Abs(first.X - end.X) + Math.Abs(first.Y - end.Y) < Math.Abs(last.X - end.X) + Math.Abs(last.Y - end.Y) ? last : first;
    }

    /// <summary>The nearest point of another line within the tolerance.</summary>
    static private (Coordinate Point, int Other)? Undershoot(End end, SpatialIndex<(int Index, IPolyline2D Line)> index, double tolerance)
    {
        var box = new Envelope2D(end.Point.X, end.Point.Y, end.Point.X, end.Point.Y).Expand(tolerance);
        (Coordinate Point, int Other, double Distance)? best = null;
        foreach (var other in index.Query(box).Where(o => o.Index != end.Line).OrderBy(o => o.Index))
        {
            if (other.Line.ProjectDetailed(end.Point) is { } projection && projection.Distance <= tolerance
                && (best is null || projection.Distance < best.Value.Distance))
            {
                best = (projection.Point, other.Index, projection.Distance);
            }
        }
        return best is { } b ? (b.Point, b.Other) : null;
    }

    #endregion

    #region Crossings: missing nodes and overlapping lines

    private readonly record struct Segment(int Line, Coordinate A, Coordinate B);

    static private void Crossings(List<(int Index, IPolyline2D Line)> lines, Options options, IssueList issues, IGeometryFactory factory,
        CancellationToken cancellationToken)
    {
        var segments = new List<Segment>();
        var vertices = new Dictionary<int, HashSet<(double, double)>>();
        foreach (var (index, line) in lines)
        {
            var set = vertices[index] = new HashSet<(double, double)>();
            for (var p = 0; p < line.PathCount; p++)
            {
                var path = line[p];
                for (var i = 0; i < path.PointCount; i++)
                {
                    set.Add(Key(path[i].X, path[i].Y));
                    if (i > 0 && (path[i].X != path[i - 1].X || path[i].Y != path[i - 1].Y))
                    {
                        segments.Add(new Segment(index, new Coordinate(path[i - 1].X, path[i - 1].Y), new Coordinate(path[i].X, path[i].Y)));
                    }
                }
            }
        }
        var segmentIndex = segments.ToSpatialIndex(s => Box(s).Expand(Near));

        var missing = new HashSet<(int, int, (double, double))>();
        var shared = new Dictionary<(int, int), List<ReadOnlyMemory<Coordinate>>>();
        foreach (var s in segments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var t in segmentIndex.Query(Box(s)))
            {
                if (t.Line <= s.Line)
                {
                    continue;
                }
                switch (Intersect(s, t))
                {
                    case (Coordinate point, null):
                        // a node is a vertex of both lines there
                        var key = Key(point.X, point.Y);
                        if (options.MissingNodes && !(IsVertex(vertices[s.Line], point) && IsVertex(vertices[t.Line], point))
                            && missing.Add((s.Line, t.Line, key)))
                        {
                            issues.Add(new Issue(MissingNodes, GisSpatial.Point(point), [s.Line, t.Line]));
                        }
                        break;
                    case (Coordinate from, Coordinate to):
                        if (!shared.TryGetValue((s.Line, t.Line), out var parts))
                        {
                            shared[(s.Line, t.Line)] = parts = new List<ReadOnlyMemory<Coordinate>>();
                        }
                        parts.Add(new[] { from, to });
                        break;
                }
            }
        }

        if (options.OverlappingLines)
        {
            foreach (var ((a, b), parts) in shared)
            {
                var merged = factory.CreatePolyline(parts.ToArray(), null).LineMerge(factory: factory);
                issues.Add(new Issue(OverlappingLines, merged, [a, b]));
            }
        }
    }

    static private Envelope2D Box(Segment s)
        => new(Math.Min(s.A.X, s.B.X), Math.Min(s.A.Y, s.B.Y), Math.Max(s.A.X, s.B.X), Math.Max(s.A.Y, s.B.Y));

    static private (double, double) Key(double x, double y) => (Math.Round(x / Near) * Near, Math.Round(y / Near) * Near);

    static private bool IsVertex(HashSet<(double, double)> vertices, Coordinate point)
    {
        for (var dx = -1; dx <= 1; dx++)
        {
            for (var dy = -1; dy <= 1; dy++)
            {
                if (vertices.Contains(Key(point.X + dx * Near, point.Y + dy * Near)))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>Where two segments meet: no point, one point, or a shared part (from, to) when they are collinear.</summary>
    static private (Coordinate, Coordinate?)? Intersect(Segment s, Segment t)
    {
        double rx = s.B.X - s.A.X, ry = s.B.Y - s.A.Y, qx = t.B.X - t.A.X, qy = t.B.Y - t.A.Y;
        var denominator = rx * qy - ry * qx;
        double wx = t.A.X - s.A.X, wy = t.A.Y - s.A.Y;
        var lengthS = Math.Sqrt(rx * rx + ry * ry);
        var lengthT = Math.Sqrt(qx * qx + qy * qy);

        if (Math.Abs(denominator) <= 1e-12 * lengthS * lengthT)
        {
            // parallel: shared only when on one line
            if (Math.Abs(wx * ry - wy * rx) / lengthS > Near)
            {
                return null;
            }
            var t0 = (wx * rx + wy * ry) / (lengthS * lengthS);
            var t1 = ((t.B.X - s.A.X) * rx + (t.B.Y - s.A.Y) * ry) / (lengthS * lengthS);
            var from = Math.Max(0, Math.Min(t0, t1));
            var to = Math.Min(1, Math.Max(t0, t1));
            if ((to - from) * lengthS > Near)
            {
                return (At(s, from), At(s, to));
            }
            if (to - from >= -Near / lengthS)
            {
                return (At(s, Math.Clamp(from, 0, 1)), null);
            }
            return null;
        }

        var u = (wx * qy - wy * qx) / denominator;
        var v = (wx * ry - wy * rx) / denominator;
        double slackS = Near / lengthS, slackT = Near / lengthT;
        if (u < -slackS || u > 1 + slackS || v < -slackT || v > 1 + slackT)
        {
            return null;
        }
        return (At(s, Math.Clamp(u, 0, 1)), null);
    }

    static private Coordinate At(Segment s, double f) => new(s.A.X + (s.B.X - s.A.X) * f, s.A.Y + (s.B.Y - s.A.Y) * f);

    #endregion

    #region Duplicates

    static private void DuplicateGeometries(IReadOnlyList<IGeometry2D?> geometries, Options options, IssueList issues, CancellationToken cancellationToken)
    {
        var compared = geometries.Select(g => g is null || GisSpatial.IsEmpty(g) ? null
            : options.Tolerance > 0 ? g.SnapToGrid(options.Tolerance, GisSpatial.Factory) : g).ToList();
        var index = compared.Select((g, i) => (Index: i, Geometry: g)).Where(g => g.Geometry is not null).ToSpatialIndex(g => g.Geometry!.Envelope());
        var reach = Math.Max(options.Tolerance, Near);
        var groupOf = new int[geometries.Count];
        Array.Fill(groupOf, -1);
        var groups = new List<List<int>>();

        for (var i = 0; i < compared.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (compared[i] is not { } geometry || groupOf[i] >= 0)
            {
                continue;
            }
            var envelope = geometry.Envelope();
            List<int>? group = null;
            foreach (var other in index.Query(envelope).Where(o => o.Index > i && groupOf[o.Index] < 0).OrderBy(o => o.Index))
            {
                var e = other.Geometry!.Envelope();
                if (Math.Abs(e.MinX - envelope.MinX) > reach || Math.Abs(e.MinY - envelope.MinY) > reach
                    || Math.Abs(e.MaxX - envelope.MaxX) > reach || Math.Abs(e.MaxY - envelope.MaxY) > reach)
                {
                    continue;
                }
                if (!geometry.EqualsTopo(other.Geometry))
                {
                    continue;
                }
                if (group is null)
                {
                    group = [i];
                    groupOf[i] = groups.Count;
                    groups.Add(group);
                }
                group.Add(other.Index);
                groupOf[other.Index] = groupOf[i];
            }
        }
        foreach (var group in groups)
        {
            issues.Add(new Issue(Duplicates, geometries[group[0]]!, group));
        }
    }

    #endregion

    static private int[] Order(int a, int b) => a == b ? [a] : a < b ? [a, b] : [b, a];

    /// <summary>The issues found so far; stops a run on data broken through and through.</summary>
    private sealed class IssueList(int max)
    {
        private readonly List<Issue> _issues = new();

        public void Add(Issue issue)
        {
            if (_issues.Count >= max)
            {
                throw new TooManyIssuesException(_issues.Count);
            }
            _issues.Add(issue);
        }

        // by the first feature involved, then the rule, then where they were found
        public List<Issue> Sorted() => _issues
            .Select((issue, i) => (Issue: issue, Found: i))
            .OrderBy(x => x.Issue.Features.Count > 0 ? x.Issue.Features[0] : int.MaxValue)
            .ThenBy(x => Array.IndexOf(RuleOrder, x.Issue.Rule))
            .ThenBy(x => x.Found)
            .Select(x => x.Issue)
            .ToList();
    }
}

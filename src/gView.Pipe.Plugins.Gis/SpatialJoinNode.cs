using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Plugins.Gis.FeatureSets;
using SpatialNET;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

public enum GisJoinOperation
{
    [PipeEnumValue("One feature per overlapping pair of main and overlay, with the shared part as geometry and the properties of both")]
    Intersect,

    [PipeEnumValue("The part of each main feature that lies inside the overlay features, e.g. lines cut to a district")]
    Clip,

    [PipeEnumValue("The part of each main feature that lies outside the overlay features")]
    Difference,

    [PipeEnumValue("Adds the properties of matching overlay features to each main feature; the geometry stays")]
    Join,

    [PipeEnumValue("Splits the polygons or lines of the main input along the lines of the overlay, one item per piece with the properties of the main feature, e.g. parcels along a road")]
    Cut,

    [PipeEnumValue("Finds the nearest overlay line of each main point and adds where the point lies along it: position, fraction, offset and distance. The geometry stays, or becomes the point on the line", Label = "Locate along line")]
    LocateAlongLine,

    [PipeEnumValue("Moves the main geometries onto the overlay geometries within Tolerance, e.g. the parcels of a new survey onto the existing ones; the overlay stays. Needs a projected srs")]
    Snap
}

public enum GisJoinUnmatched
{
    [PipeEnumValue("Main features without a match stay in the output, without overlay properties")]
    Keep,

    [PipeEnumValue("Main features without a match are left out")]
    Drop,

    [PipeEnumValue("Main features without a match go to an output Unmatched of their own, e.g. house connections that touch no main", Label = "Output")]
    Output
}

public enum GisSnapTo
{
    [PipeEnumValue("Vertices within the tolerance move onto the overlay, and overlay vertices near a segment are inserted, so neighbours share their boundary")]
    Vertices,

    [PipeEnumValue("Only the loose ends of lines move, e.g. connection lines that stop short of the main")]
    Ends
}

public enum GisSnapEnds
{
    [PipeEnumValue("The end moves to the nearest point of the overlay")]
    Nearest,

    [PipeEnumValue("The last segment is extended in its direction up to the overlay; an end whose extension misses it stays")]
    Extend,

    [PipeEnumValue("Extended when that meets the overlay within the tolerance, else moved to the nearest point", Label = "Extend or nearest")]
    ExtendOrNearest
}

public enum GisJoinRelation
{
    [PipeEnumValue("Main and overlay touch or overlap")]
    Intersects,

    [PipeEnumValue("The main feature lies completely inside the overlay feature, e.g. a point in a parcel")]
    Within,

    [PipeEnumValue("The main feature completely contains the overlay feature")]
    Contains,

    [PipeEnumValue("The overlay features closest to the main feature, Count of them within Max distance, each with distance and rank")]
    Nearest,

    [PipeEnumValue("The boundaries meet but the insides don't, e.g. the parcels next to a road parcel")]
    Touches,

    [PipeEnumValue("A line runs through the other geometry, e.g. lines that cross a district boundary")]
    Crosses,

    [PipeEnumValue("Both have a part the other hasn't, of the same kind, e.g. planning zones that overlap partly")]
    Overlaps,

    [PipeEnumValue("The same geometry, whatever the order of the vertices or the start of a ring, e.g. features unchanged between two deliveries", Label = "Equals")]
    EqualTo,

    [PipeEnumValue("Like Contains, but the overlay feature may lie on the boundary of the main feature")]
    Covers,

    [PipeEnumValue("Like Within, but a main feature on the boundary counts, e.g. a connection that ends exactly on the parcel line", Label = "Covered by")]
    CoveredBy
}

public sealed class SpatialJoinParameters
{
    [PipeParameter(Label = "Operation", Order = 1, Expressions = false, Description = "How the main features are combined with the overlay features")]
    public GisJoinOperation Operation { get; set; } = GisJoinOperation.Join;

    [PipeParameter(Label = "Relation", Order = 2, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["join"],
        Description = "Which overlay features match a main feature")]
    public GisJoinRelation Relation { get; set; } = GisJoinRelation.Intersects;

    [PipeParameter(Label = "Max distance", Order = 3, Expressions = false, ShowWhen = nameof(Relation), ShowWhenValues = ["nearest"],
        Description = "Overlay features further away don't match, e.g. 50; 0 has no limit")]
    [Range(0, double.MaxValue)]
    public double MaxDistance { get; set; }

    [PipeParameter(Label = "Count", Order = 3, Expressions = false, ShowWhen = nameof(Relation), ShowWhenValues = ["nearest"],
        Description = "How many of the nearest overlay features match, e.g. 3 for the three nearest hydrants; each gives its own item")]
    [Range(1, 1000)]
    public int Count { get; set; } = 1;

    [PipeParameter(Label = "First match only", Order = 4, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["intersect", "join"],
        Description = "One output item per main feature with the first match; else one per match. Nearest uses Count instead")]
    public bool FirstMatchOnly { get; set; }

    [PipeParameter(Label = "Prefix", Order = 5, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["intersect", "join", "locateAlongLine", "snap"],
        Description = "Prefix of the overlay properties, e.g. join_ makes name join_name; also of distance and rank (Nearest), position, fraction, offset (Locate along line) and snapped (Snap)")]
    public string Prefix { get; set; } = "join_";

    [PipeParameter(Label = "Unmatched", Order = 6, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["join", "locateAlongLine"],
        Description = "What happens to main features without a match: keep them, drop them, or send them to the output Unmatched")]
    public GisJoinUnmatched Unmatched { get; set; } = GisJoinUnmatched.Keep;

    [PipeParameter(Label = "Tolerance", Order = 6, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["snap", "cut"],
        Description = "Snap: how far a geometry may move, e.g. 0.05; Cut: how far an overlay point may lie from the line it splits, e.g. 0.01. Units of the srs")]
    [Range(0, double.MaxValue)]
    public double Tolerance { get; set; }

    [PipeParameter(Label = "Snap to", Order = 7, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["snap"],
        Description = "Whether all vertices move onto the overlay or only the loose ends of lines")]
    public GisSnapTo SnapTo { get; set; } = GisSnapTo.Vertices;

    [PipeParameter(Label = "Ends", Order = 7, Expressions = false, ShowWhen = nameof(SnapTo), ShowWhenValues = ["ends"],
        Description = "How a loose end reaches the overlay")]
    public GisSnapEnds SnapEnds { get; set; } = GisSnapEnds.Nearest;

    [PipeParameter(Label = "Locate max distance", Order = 8, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["locateAlongLine"],
        Description = "Lines further away from the point don't match, e.g. 20; 0 has no limit")]
    [Range(0, double.MaxValue)]
    public double LocateMaxDistance { get; set; }

    [PipeParameter(Label = "Point on the line", Order = 9, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["locateAlongLine"],
        Description = "The geometry becomes the point on the line nearest to the main point, e.g. to snap it; else the point stays where it is")]
    public bool PointOnLine { get; set; }

    [PipeParameter(Label = "Keep empty results", Order = 7, Expressions = false, Advanced = true, ShowWhen = nameof(Operation), ShowWhenValues = ["clip", "difference"],
        Description = "Keeps main features whose result is empty with geometry null; else they are dropped")]
    public bool KeepEmpty { get; set; }
}

[PipeNode("2b7d5f9e-8a1c-4e3b-9d6f-4c0a2e8b7d15", "Spatial Join",
    Category = "GIS", Version = 2,
    Description = "Combines GeoJSON items of two inputs by location: intersect, clip, difference, cut, snap, or join the properties of "
                  + "overlay features that intersect, touch, cross, overlap, equal, contain or are nearest. Works on the coordinates of the items with SpatialNET.",
    Inputs = [MainPort, OverlayPort])]
[PipeNodeExamples]
public sealed class SpatialJoinNode : IPipeNode<SpatialJoinParameters>, IPipeDynamicPorts, IPipeNodeMigration
{
    public const string MainPort = PipePorts.Main;
    public const string OverlayPort = "overlay";
    public const string UnmatchedPort = "unmatched";

    /// <summary>Version 2 (ADR 0011): Keep unmatched became Unmatched with Keep, Drop and Output.</summary>
    public JsonObject MigrateParameters(int fromVersion, JsonObject parameters)
    {
        if (fromVersion < 2 && parameters["keepUnmatched"] is JsonValue keep)
        {
            parameters["unmatched"] = keep.GetValueKind() == System.Text.Json.JsonValueKind.False ? "drop" : "keep";
            parameters.Remove("keepUnmatched");
        }
        return parameters;
    }

    public IReadOnlyList<PipePort> GetInputs(JsonObject parameters) => [new PipePort(MainPort), new PipePort(OverlayPort)];

    public IReadOnlyList<PipePort> GetOutputs(JsonObject parameters)
        => HasUnmatchedPort(parameters)
            ? [new PipePort(PipePorts.Main), new PipePort(UnmatchedPort, "Unmatched")]
            : [new PipePort(PipePorts.Main)];

    static private bool HasUnmatchedPort(JsonObject parameters)
        => parameters["unmatched"]?.ToString().Equals("output", StringComparison.OrdinalIgnoreCase) == true
           && (parameters["operation"]?.ToString() ?? "join") is "join" or "locateAlongLine";

    public async Task<PipeNodeResult> ExecuteAsync(IPipeNodeContext context, CancellationToken cancellationToken)
    {
        var mainInput = GisFeatureSets.Input(context, MainPort);
        var overlayInput = GisFeatureSets.Input(context, OverlayPort);
        var main = mainInput.Items;
        var parameters = context.GetParameters<SpatialJoinParameters>(main.Count > 0 && !mainInput.IsSets ? main[0] : null);

        var srs = GisSpatial.CommonSrs(main, "The main items");
        var overlaySrs = GisSpatial.CommonSrs(overlayInput.Items, "The overlay items");
        if (srs is not null && overlaySrs is not null && srs != overlaySrs)
        {
            throw new PipeException($"Main (EPSG:{srs}) and overlay (EPSG:{overlaySrs}) have different coordinate systems; project one of them first");
        }
        if (parameters.Operation == GisJoinOperation.Join && parameters.Relation == GisJoinRelation.Nearest && parameters.MaxDistance > 0)
        {
            GisSpatial.RequireProjected(srs ?? overlaySrs, "Max distance");
        }
        if (parameters.Operation == GisJoinOperation.Snap)
        {
            if (parameters.Tolerance <= 0)
            {
                throw new PipeException("Snap needs a Tolerance, how far a geometry may move, e.g. 0.05");
            }
            GisSpatial.RequireProjected(srs ?? overlaySrs, "Snap");
        }

        // the overlay is needed as a whole for the index: a set is read completely, as geometries rather than GeoJSON
        var overlays = new List<(PipeItem Item, IGeometry2D Geometry)>();
        if (overlayInput.IsSets)
        {
            await foreach (var (item, geometry) in overlayInput.FeaturesAsync(cancellationToken: cancellationToken))
            {
                if (geometry is not null)
                {
                    overlays.Add((item, geometry));
                }
            }
        }
        else
        {
            overlays.AddRange(overlayInput.Items.Select(item => (Item: item, Geometry: GisSpatial.Geometry(item)))
                .Where(o => o.Geometry is not null)
                .Select(o => (o.Item, Geometry: o.Geometry!)));
        }
        var index = overlays.ToSpatialIndex(o => o.Geometry.Envelope());
        var factory = GisSpatial.Factory;

        // clip and difference work against all overlay geometries at once
        IGeometry2D? union = parameters.Operation is GisJoinOperation.Clip or GisJoinOperation.Difference && overlays.Count > 0
            ? overlays.Select(o => o.Geometry).UnionAll(factory: factory)
            : null;

        // cut works with the lines of the overlay
        var cutLines = parameters.Operation == GisJoinOperation.Cut ? overlays.Select(o => o.Geometry).OfType<IPolyline2D>().ToList() : [];
        var cutter = cutLines.Count > 0 ? (IPolyline2D)cutLines.UnionAll(factory: factory) : null;
        // and its points split lines where they lie on them (ADR 0011)
        var cutPoints = parameters.Operation == GisJoinOperation.Cut
            ? overlays.SelectMany(o => GisNoding.Points(o.Geometry)).ToList()
            : [];
        var cutPointIndex = cutPoints.ToSpatialIndex(p => p.Envelope());
        if (parameters.Operation == GisJoinOperation.LocateAlongLine)
        {
            GisSpatial.RequireProjected(srs ?? overlaySrs, "Locate along line");
        }
        var overlayExtent = overlays.Count == 0 ? Envelope2D.Empty
            : overlays.Select(o => o.Geometry.Envelope()).Aggregate((a, b) => a.Union(b));

        // a main feature without a match: kept, dropped or sent to Unmatched
        IEnumerable<Result> NoMatch(PipeItem item, IGeometry2D? geometry)
            => parameters.Unmatched switch
            {
                GisJoinUnmatched.Keep => [new Result(item.Clone(), geometry, false)],
                GisJoinUnmatched.Output => [new Result(item.Clone(), geometry, false, Unmatched: true)],
                _ => []
            };

        // the results of one main feature: a new item each, and its geometry when that is new
        IEnumerable<Result> Process(PipeItem item, IGeometry2D? geometry)
        {
            switch (parameters.Operation)
            {
                case GisJoinOperation.Snap:
                    if (geometry is null)
                    {
                        yield return new Result(item.Clone(), null, false);
                        break;
                    }
                    var snappedGeometry = Snap(geometry, index, parameters, factory);
                    var moved = !ReferenceEquals(snappedGeometry, geometry) && !snappedGeometry.EqualsExact(geometry);
                    var snappedItem = item.Clone();
                    var snapProperties = snappedItem.Json["properties"] as JsonObject ?? new JsonObject();
                    snappedItem.Json["properties"] = snapProperties;
                    snapProperties[$"{parameters.Prefix}snapped"] = moved;
                    yield return new Result(snappedItem, moved ? snappedGeometry : geometry, moved);
                    break;

                case GisJoinOperation.Clip:
                case GisJoinOperation.Difference:
                    IGeometry2D? result = geometry is null ? null
                        : union is null ? (parameters.Operation == GisJoinOperation.Clip ? null : geometry)
                        : parameters.Operation == GisJoinOperation.Clip ? geometry.Intersection(union, factory: factory) : geometry.Difference(union, factory: factory);
                    if (!GisSpatial.IsEmpty(result) || parameters.KeepEmpty)
                    {
                        yield return new Result(item.Clone(), GisSpatial.IsEmpty(result) ? null : result, true);
                    }
                    break;

                case GisJoinOperation.Cut:
                    var pieces = geometry switch
                    {
                        null => [],
                        IPolygon2D polygon when cutter is not null => polygon.Cut(cutter, factory).Cast<IGeometry2D>().ToList(),
                        IPolyline2D line => GisNoding.SplitAtPoints(cutter is null ? [line] : line.Cut(cutter, factory), cutPointIndex, parameters.Tolerance, factory)
                            .Cast<IGeometry2D>().ToList(),
                        _ => [geometry]   // points can't be cut
                    };
                    foreach (var piece in pieces)
                    {
                        yield return new Result(item.Clone(), piece, true);
                    }
                    break;

                case GisJoinOperation.LocateAlongLine:
                    if (geometry is not null and not IPoint2D)
                    {
                        throw new PipeException("Locate along line needs points as main features, e.g. the centroids of the features");
                    }
                    var located = geometry is IPoint2D point ? Locate(point, overlays, parameters) : null;
                    if (located is null)
                    {
                        foreach (var unmatched in NoMatch(item, geometry))
                        {
                            yield return unmatched;
                        }
                        break;
                    }
                    var result2 = item.Clone();
                    var props = result2.Json["properties"] as JsonObject ?? new JsonObject();
                    result2.Json["properties"] = props;
                    props[$"{parameters.Prefix}position"] = located.Value.Projection.Position;
                    props[$"{parameters.Prefix}fraction"] = located.Value.Length > 0 ? located.Value.Projection.Position / located.Value.Length : 0;
                    props[$"{parameters.Prefix}offset"] = located.Value.Projection.Offset;
                    props[$"{parameters.Prefix}distance"] = located.Value.Projection.Distance;
                    yield return parameters.PointOnLine
                        ? new Result(Joined(result2, located.Value.Line, parameters.Prefix), GisSpatial.Point(located.Value.Projection.Point), true)
                        : new Result(Joined(result2, located.Value.Line, parameters.Prefix), geometry, false);
                    break;

                case GisJoinOperation.Intersect:
                    if (geometry is null)
                    {
                        break;
                    }
                    foreach (var match in index.Query(geometry).Where(o => geometry.Intersects(o.Geometry)))
                    {
                        var shared = geometry.Intersection(match.Geometry, factory: factory);
                        if (GisSpatial.IsEmpty(shared))
                        {
                            continue;
                        }
                        yield return new Result(Joined(item.Clone(), match.Item, parameters.Prefix), shared, true);
                        if (parameters.FirstMatchOnly)
                        {
                            break;
                        }
                    }
                    break;

                case GisJoinOperation.Join:
                    var matches = geometry is null ? [] : Matches(geometry, overlays, index, overlayExtent, parameters);
                    if (matches.Count == 0)
                    {
                        foreach (var unmatched in NoMatch(item, geometry))
                        {
                            yield return unmatched;
                        }
                        break;
                    }
                    var nearest = parameters.Relation == GisJoinRelation.Nearest;
                    for (var m = 0; m < (parameters.FirstMatchOnly && !nearest ? 1 : matches.Count); m++)
                    {
                        var joined = Joined(item.Clone(), matches[m].Item, parameters.Prefix);
                        if (nearest)
                        {
                            var properties = (JsonObject)joined.Json["properties"]!;
                            properties[$"{parameters.Prefix}distance"] = matches[m].Distance;
                            properties[$"{parameters.Prefix}rank"] = m + 1;
                        }
                        yield return new Result(joined, geometry, false);
                    }
                    break;
            }
        }

        var withUnmatched = parameters.Unmatched == GisJoinUnmatched.Output
                            && parameters.Operation is GisJoinOperation.Join or GisJoinOperation.LocateAlongLine;
        if (mainInput.IsSets)
        {
            // feature by feature from set to set (gview-pipe ADR 0049)
            var progress = new GisProgress(context, parameters.Operation == GisJoinOperation.Snap ? "snapped" : "joined").CountInBackground(main, cancellationToken);
            await using var writer = await GisFeatureSets.CreateAsync(context, cancellationToken: cancellationToken);
            await using var unmatchedWriter = withUnmatched ? await GisFeatureSets.CreateAsync(context, cancellationToken: cancellationToken) : null;
            await foreach (var (item, geometry) in mainInput.FeaturesAsync(cancellationToken: cancellationToken))
            {
                progress.Step();
                foreach (var result in Process(item, geometry))
                {
                    (result.Unmatched ? unmatchedWriter! : writer).Add(GisFeature.FromItem(result.Item, result.Geometry, useGeometry: true));
                }
            }
            progress.Done();
            return unmatchedWriter is null
                ? PipeNodeResult.FromMain([await writer.CompleteAsync(cancellationToken)])
                : PipeNodeResult.FromPorts((PipePorts.Main, [await writer.CompleteAsync(cancellationToken)]),
                    (UnmatchedPort, [await unmatchedWriter.CompleteAsync(cancellationToken)]));
        }

        var output = new List<PipeItem>();
        var unmatchedOutput = new List<PipeItem>();
        foreach (var item in main)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var result in Process(item, GisSpatial.Geometry(item)))
            {
                if (result.Changed)
                {
                    result.Item.Json["geometry"] = GisSpatial.ToJson(result.Geometry);
                }
                (result.Unmatched ? unmatchedOutput : output).Add(result.Item);
            }
        }

        return withUnmatched
            ? PipeNodeResult.FromPorts((PipePorts.Main, output), (UnmatchedPort, unmatchedOutput))
            : PipeNodeResult.FromMain(output);
    }

    /// <summary>One result of a main feature: its item, its geometry, whether that is new, and whether it goes to Unmatched.</summary>
    private readonly record struct Result(PipeItem Item, IGeometry2D? Geometry, bool Changed, bool Unmatched = false);

    /// <summary>The geometry moved onto the overlay geometries within the tolerance, one after the other in overlay order.</summary>
    static private IGeometry2D Snap(IGeometry2D geometry, SpatialIndex<(PipeItem Item, IGeometry2D Geometry)> index, SpatialJoinParameters parameters,
        IGeometryFactory factory)
    {
        var mode = parameters.SnapTo == GisSnapTo.Ends ? SnapMode.Ends : SnapMode.Vertices;
        var ends = parameters.SnapEnds switch
        {
            GisSnapEnds.Extend => SpatialNET.SnapEnds.Extend,
            GisSnapEnds.ExtendOrNearest => SpatialNET.SnapEnds.ExtendOrNearest,
            _ => SpatialNET.SnapEnds.Nearest
        };
        var snapped = geometry;
        foreach (var target in index.Query(geometry.Envelope().Expand(parameters.Tolerance)).ToList())
        {
            if (snapped.IsWithinDistance(target.Geometry, parameters.Tolerance))
            {
                snapped = snapped.SnapTo(target.Geometry, parameters.Tolerance, mode, ends, factory);
            }
        }
        return snapped;
    }

    // the nearest line of the overlay and where the point lies along it
    static private (PipeItem Line, LineProjection Projection, double Length)? Locate(IPoint2D point,
        List<(PipeItem Item, IGeometry2D Geometry)> overlays, SpatialJoinParameters parameters)
    {
        var nearest = overlays
            .Where(o => o.Geometry is IPolyline2D)
            .Select(o => (o.Item, Line: (IPolyline2D)o.Geometry, Distance: point.Distance(o.Geometry)))
            .Where(o => parameters.LocateMaxDistance <= 0 || o.Distance <= parameters.LocateMaxDistance)
            .OrderBy(o => o.Distance)
            .FirstOrDefault();
        if (nearest.Item is null || nearest.Line.ProjectDetailed(point) is not { } projection)
        {
            return null;
        }
        return (nearest.Item, projection, nearest.Line.Length());
    }

    static private List<(PipeItem Item, double Distance)> Matches(IGeometry2D geometry, List<(PipeItem Item, IGeometry2D Geometry)> overlays,
        SpatialIndex<(PipeItem Item, IGeometry2D Geometry)> index, Envelope2D overlayExtent, SpatialJoinParameters parameters)
    {
        if (parameters.Relation == GisJoinRelation.Nearest)
        {
            return Nearest(geometry, overlays, index, overlayExtent, Math.Max(parameters.Count, 1), parameters.MaxDistance);
        }

        // every relation needs the envelopes to meet, so the index finds all candidates
        return index.Query(geometry)
            .Where(o => parameters.Relation switch
            {
                GisJoinRelation.Within => geometry.Within(o.Geometry),
                GisJoinRelation.Contains => geometry.Contains(o.Geometry),
                GisJoinRelation.Touches => geometry.Touches(o.Geometry),
                GisJoinRelation.Crosses => geometry.Crosses(o.Geometry),
                GisJoinRelation.Overlaps => geometry.Overlaps(o.Geometry),
                GisJoinRelation.EqualTo => geometry.EqualsTopo(o.Geometry),
                GisJoinRelation.Covers => geometry.Covers(o.Geometry),
                GisJoinRelation.CoveredBy => geometry.CoveredBy(o.Geometry),
                _ => geometry.Intersects(o.Geometry)
            })
            .Select(o => (o.Item, 0d))
            .ToList();
    }

    /// <summary>
    /// The k nearest overlay features by the spatial index (ADR 0011): for a point the best-first search of the index with the
    /// exact distance; for other geometries a box around the geometry that doubles until k features lie within its distance.
    /// Equal distances keep the order of the overlay.
    /// </summary>
    static internal List<(PipeItem Item, double Distance)> Nearest(IGeometry2D geometry, List<(PipeItem Item, IGeometry2D Geometry)> overlays,
        SpatialIndex<(PipeItem Item, IGeometry2D Geometry)> index, Envelope2D overlayExtent, int count, double maxDistance)
    {
        if (overlays.Count == 0)
        {
            return [];
        }
        var order = new Dictionary<PipeItem, int>(ReferenceEqualityComparer.Instance);
        IEnumerable<(PipeItem Item, double Distance)> Ranked(IEnumerable<(PipeItem Item, IGeometry2D Geometry)> candidates)
            => candidates
                .Select(o => (o.Item, Distance: geometry.Distance(o.Geometry)))
                .Where(o => maxDistance <= 0 || o.Distance <= maxDistance)
                .OrderBy(o => o.Distance)
                .ThenBy(o => OrderOf(o.Item));
        int OrderOf(PipeItem item)
        {
            if (order.Count == 0)
            {
                for (var i = 0; i < overlays.Count; i++)
                {
                    order.TryAdd(overlays[i].Item, i);
                }
            }
            return order.GetValueOrDefault(item, int.MaxValue);
        }

        if (geometry is IPoint2D point)
        {
            // one more than asked, to keep the overlay order of a tie at the last place
            var found = index.Nearest(new Coordinate(point.X, point.Y), Math.Min(count + 1, overlays.Count), (o, _) => o.Geometry.Distance(point));
            var ranked = Ranked(found).ToList();
            if (ranked.Count > count && ranked[count].Distance == ranked[count - 1].Distance)
            {
                // a tie across the edge of k: take all features at that distance and sort them by overlay order
                var edge = ranked[count - 1].Distance;
                ranked = Ranked(index.Query(point.Envelope().Expand(edge))).ToList();
            }
            return ranked.Take(count).ToList();
        }

        var envelope = geometry.Envelope();
        // no overlay feature is further away than this: the gap of the boxes plus both their sizes
        var reach = overlayExtent.Width + overlayExtent.Height + envelope.Width + envelope.Height + Distance(envelope, overlayExtent);
        var radius = maxDistance > 0 ? Math.Min(maxDistance, Math.Max(reach / 64, 1e-9)) : Math.Max(reach / 64, 1e-9);
        while (true)
        {
            var within = Ranked(index.Query(envelope.Expand(radius))).Where(o => o.Distance <= radius).ToList();
            if (within.Count >= count || radius >= reach || (maxDistance > 0 && radius >= maxDistance))
            {
                return within.Take(count).ToList();
            }
            radius = maxDistance > 0 ? Math.Min(radius * 2, maxDistance) : radius * 2;
        }
    }

    // the gap between two boxes, 0 when they meet
    static private double Distance(Envelope2D a, Envelope2D b)
    {
        var dx = Math.Max(0, Math.Max(a.MinX - b.MaxX, b.MinX - a.MaxX));
        var dy = Math.Max(0, Math.Max(a.MinY - b.MaxY, b.MinY - a.MaxY));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    // the properties of the overlay feature, with a prefix, next to those of the main feature
    static private PipeItem Joined(PipeItem result, PipeItem overlay, string prefix)
    {
        var properties = result.Json["properties"] as JsonObject ?? new JsonObject();
        result.Json["properties"] = properties;
        foreach (var (name, value) in GisSpatial.Properties(overlay))
        {
            properties[$"{prefix}{name}"] = value?.DeepClone();
        }
        if (overlay.Json["id"] is { } id)
        {
            properties[$"{prefix}id"] = id.DeepClone();
        }
        return result;
    }
}

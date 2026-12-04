using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Plugins.Gis.FeatureSets;
using Microsoft.Extensions.Logging;
using SpatialNET;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

public enum GisAggregateOperation
{
    [PipeEnumValue("Merges the geometries per group of equal field values into one feature, e.g. all lines of a feeder; with aggregates of fields")]
    Dissolve,

    [PipeEnumValue("Merges all geometries into one feature without properties", Label = "Union all")]
    UnionAll,

    [PipeEnumValue("One cell per point: the area closer to it than to any other point; the cell keeps the properties of its point")]
    Voronoi,

    [PipeEnumValue("Triangles between all vertices, one feature per triangle")]
    Delaunay,

    [PipeEnumValue("The smallest convex polygon around all geometries", Label = "Convex hull")]
    ConvexHull,

    [PipeEnumValue("A tighter polygon around all geometries, e.g. around the houses of a village", Label = "Concave hull")]
    ConcaveHull,

    [PipeEnumValue("Joins lines that meet at their ends into longer lines", Label = "Line merge")]
    LineMerge,

    [PipeEnumValue("One polygon per area enclosed by the lines, e.g. parcels from boundary lines; lines that enclose nothing are left out")]
    Polygonize,

    [PipeEnumValue("Splits each line where another line crosses it or ends on it, one item per piece with the properties of its line, e.g. a network before Network Trace; with Tolerance loose ends are moved onto the line first", Label = "Node lines")]
    NodeLines,

    [PipeEnumValue("Snaps the features to each other within Tolerance, in input order: each onto those before it, e.g. the parcels of one delivery so neighbours share their borders. Needs a projected srs", Label = "Snap together")]
    SnapTogether,

    [PipeEnumValue("Lays all polygons on top of each other: every piece covered by a different set of them becomes a feature with overlaps and ids, e.g. where planning zones overlap", Label = "Overlay areas")]
    Overlay
}

public enum GisOverlayProperties
{
    [PipeEnumValue("sources: id and properties of every polygon above the piece, e.g. sources[0].properties.zone")]
    List,

    [PipeEnumValue("The properties of the first polygon above the piece in input order, flat, e.g. after sorting by priority")]
    First,

    [PipeEnumValue("Only overlaps and ids")]
    None
}

public sealed class SpatialAggregateParameters
{
    [PipeParameter(Label = "Operation", Order = 1, Expressions = false, Description = "What to compute from all input items together")]
    public GisAggregateOperation Operation { get; set; } = GisAggregateOperation.Dissolve;

    [PipeParameter(Label = "Group by", Order = 2, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["dissolve", "overlay"],
        Description = "Properties whose equal values form a group, e.g. feeder or district; Dissolve merges each group into one feature, Overlay overlays each group by itself. Empty: all together")]
    public List<string> GroupBy { get; set; } = new();

    [PipeParameter(Label = "Aggregates", Order = 3, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["dissolve"],
        Description = "Output property → function, e.g. lines → count, total → sum(length); functions count, sum, min, max, avg, first, list. id is the object id of the item, e.g. min(id)")]
    public Dictionary<string, string> Aggregates { get; set; } = new();

    [PipeParameter(Label = "Threads", Order = 7, Expressions = false, Advanced = true, ShowWhen = nameof(Operation), ShowWhenValues = ["dissolve"],
        Description = "Unions a dissolve of a record set runs at the same time, e.g. 4 to leave cores to others; 0 uses all processors")]
    [Range(0, 256)]
    public int Threads { get; set; }

    [PipeParameter(Label = "Edge length ratio", Order = 4, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["concaveHull"],
        Description = "Between 0 and 1: 1 is the convex hull, smaller values follow the shape more closely, e.g. 0.3")]
    [Range(0.0, 1.0)]
    public double EdgeLengthRatio { get; set; } = 0.3;

    [PipeParameter(Label = "Clip geometry", Order = 5, ShowWhen = nameof(Operation), ShowWhenValues = ["voronoi"],
        Description = "Polygon (GeoJSON geometry or feature) or bounding box [minx, miny, maxx, maxy] the cells are cut to; empty uses an extent around the points")]
    public JsonNode? ClipGeometry { get; set; }

    [PipeParameter(Label = "Clip geometry SRS", Order = 6, ShowWhen = nameof(Operation), ShowWhenValues = ["voronoi"],
        Description = "EPSG code of the clip geometry, e.g. 31256; it must be the srs of the items, empty takes it as that")]
    public JsonNode? ClipSrs { get; set; }

    [PipeParameter(Label = "Tolerance", Order = 4, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["nodeLines", "snapTogether"],
        Description = "How far a geometry may move, in units of the srs, e.g. 0.05; Node lines: how far a loose end may stop short of a line, 0 nodes only what meets")]
    [Range(0, double.MaxValue)]
    public double Tolerance { get; set; }

    [PipeParameter(Label = "Snap to", Order = 5, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["snapTogether"],
        Description = "Whether all vertices move onto the features before them or only the loose ends of lines")]
    public GisSnapTo SnapTo { get; set; } = GisSnapTo.Vertices;

    [PipeParameter(Label = "Ends", Order = 6, Expressions = false, ShowWhen = nameof(SnapTo), ShowWhenValues = ["ends"],
        Description = "How a loose end reaches the feature it snaps to")]
    public GisSnapEnds SnapEnds { get; set; } = GisSnapEnds.Nearest;

    [PipeParameter(Label = "Properties", Order = 3, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["overlay"],
        Description = "What a piece carries besides overlaps and ids: a list of the polygons above it, the properties of the first, or nothing")]
    public GisOverlayProperties OverlayProperties { get; set; } = GisOverlayProperties.List;

    [PipeParameter(Label = "Gaps", Order = 4, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["overlay"],
        Description = "Areas enclosed by the polygons but covered by none come out too, with overlaps 0 and the ids of the polygons around, e.g. a gap between two zones")]
    public bool Gaps { get; set; }

    [PipeParameter(Label = "Grid size", Order = 8, Expressions = false, Advanced = true, ShowWhen = nameof(Operation), ShowWhenValues = ["overlay"], Placeholder = "0.001",
        Description = "Grid the borders are noded on, in units of the srs, e.g. 0.001 for millimetres, so borders that differ in the last digits give no slivers; empty lets SpatialNET choose")]
    [Range(0, double.MaxValue)]
    public double? GridSize { get; set; }

    [PipeParameter(Label = "Max features", Order = 9, Expressions = false, Advanced = true, ShowWhen = nameof(Operation), ShowWhenValues = ["overlay"],
        Description = "The node fails before the overlay if a group has more polygons, e.g. a whole state's cadastre; overlay per district with Group by instead")]
    [Range(1, int.MaxValue)]
    public int MaxFeatures { get; set; } = 200_000;
}

[PipeNode("9c4f1e7a-3d6b-4a2e-8f5c-b7a1d3e9f046", "Spatial Aggregate",
    Category = "GIS",
    Description = "Computes new features from all GeoJSON items together: dissolve by fields with aggregates, union, "
                  + "Voronoi cells, Delaunay triangles, hulls, line merge, polygonize, node lines, snap together, overlay areas. Works on the coordinates of the items with SpatialNET.")]
[PipeNodeExamples]
public sealed class SpatialAggregateNode : IPipeNode<SpatialAggregateParameters>
{
    static private readonly Regex AggregatePattern = new(@"^\s*(?<function>[a-z]+)\s*(\(\s*(?<field>[^)]*?)\s*\))?\s*$", RegexOptions.IgnoreCase);

    public async Task<PipeNodeResult> ExecuteAsync(IPipeNodeContext context, CancellationToken cancellationToken)
    {
        var input = GisFeatureSets.Input(context);
        if (input.IsSets)
        {
            return await ExecuteOnSetsAsync(context, input, cancellationToken);
        }

        var items = input.Items;
        var parameters = context.GetParameters<SpatialAggregateParameters>(items.Count > 0 ? items[0] : null);
        var srs = GisSpatial.CommonSrs(items);

        if (parameters.Operation == GisAggregateOperation.Dissolve)
        {
            return PipeNodeResult.FromMain(Dissolve(items, parameters, srs, cancellationToken).Where(f => f.Json["geometry"] is not null));
        }

        if (parameters.Operation is GisAggregateOperation.NodeLines or GisAggregateOperation.SnapTogether)
        {
            // the items stay, with id and properties; only their geometry changes, and Node lines splits them
            var geometries = items.Select(GisSpatial.Geometry).ToList();
            var reworked = new List<PipeItem>();
            foreach (var (index, geometry, part, count) in Rework(geometries, parameters, srs, context, cancellationToken))
            {
                var item = items[index].Clone();
                if (!ReferenceEquals(geometry, geometries[index]))
                {
                    item.Json["geometry"] = GisSpatial.ToJson(geometry);
                }
                if (parameters.Operation == GisAggregateOperation.NodeLines && count > 1)
                {
                    var properties = item.Json["properties"] as JsonObject ?? new JsonObject();
                    item.Json["properties"] = properties;
                    properties["part"] = part;
                }
                reworked.Add(item);
            }
            return PipeNodeResult.FromMain(reworked);
        }

        var features = items.Select(item => (Item: item, Geometry: GisSpatial.Geometry(item)))
            .Where(f => f.Geometry is not null)
            .Select(f => (f.Item, Geometry: f.Geometry!))
            .ToList();
        var output = Compute(features, parameters, srs, context);
        return PipeNodeResult.FromMain(output.Select(r => GisSpatial.Feature(r.Geometry, r.Properties, srs)).Where(f => f.Json["geometry"] is not null));
    }

    /// <summary>
    /// The set is read feature by feature (gview-pipe ADR 0049): a dissolve keeps only its groups, the other operations
    /// keep the geometries they need, not GeoJSON. The result is a record set again.
    /// </summary>
    static private async Task<PipeNodeResult> ExecuteOnSetsAsync(IPipeNodeContext context, GisInput input, CancellationToken cancellationToken)
    {
        var parameters = context.GetParameters<SpatialAggregateParameters>();
        var srs = GisFeatureSets.CommonSrs(input.Items);

        if (parameters.Operation == GisAggregateOperation.Dissolve)
        {
            return PipeNodeResult.FromMain([await DissolveSetsAsync(context, input, parameters, srs, cancellationToken)]);
        }

        if (parameters.Operation is GisAggregateOperation.NodeLines or GisAggregateOperation.SnapTogether)
        {
            // all features in memory, as the index over them needs; the features keep id and properties
            var raw = new List<GisFeature>();
            var collecting = new GisProgress(context, "collected").CountInBackground(input.Items, cancellationToken);
            await foreach (var feature in input.RawFeaturesAsync(cancellationToken: cancellationToken))
            {
                collecting.Step();
                raw.Add(feature);
            }
            collecting.Done();
            collecting.Phase($"Computing {parameters.Operation} of {raw.Count:N0} features");

            var geometries = raw.Select(f => f.Geometry()).ToList();
            await using var reworked = await GisFeatureSets.CreateAsync(context, cancellationToken: cancellationToken);
            foreach (var (index, geometry, part, count) in Rework(geometries, parameters, srs, context, cancellationToken))
            {
                var feature = raw[index];
                var properties = feature.Properties;
                if (parameters.Operation == GisAggregateOperation.NodeLines && count > 1)
                {
                    properties = (JsonObject)properties.DeepClone();
                    properties["part"] = part;
                }
                reworked.Add(new GisFeature
                {
                    Id = feature.Id, Properties = properties, Srs = feature.Srs,
                    Wkb = ReferenceEquals(geometry, geometries[index]) ? feature.Wkb : GisFeature.ToWkb(geometry)
                });
            }
            return PipeNodeResult.FromMain([await reworked.CompleteAsync(cancellationToken)]);
        }

        var features = new List<(PipeItem Item, IGeometry2D Geometry)>();
        var progress = new GisProgress(context, "collected").CountInBackground(input.Items, cancellationToken);
        await foreach (var (item, geometry) in input.FeaturesAsync(cancellationToken: cancellationToken))
        {
            progress.Step();
            if (geometry is not null)
            {
                features.Add((item, geometry));
            }
        }
        progress.Done();
        progress.Phase($"Computing {parameters.Operation} of {features.Count:N0} geometries");

        await using var writer = await GisFeatureSets.CreateAsync(context, cancellationToken: cancellationToken);
        foreach (var (geometry, properties) in Compute(features, parameters, srs, context))
        {
            if (!GisSpatial.IsEmpty(geometry))
            {
                writer.Add(new GisFeature { Properties = properties, Srs = srs, Wkb = GisFeature.ToWkb(geometry) });
            }
        }
        return PipeNodeResult.FromMain([await writer.CompleteAsync(cancellationToken)]);
    }

    static private async Task<PipeItem> DissolveSetsAsync(IPipeNodeContext context, GisInput input, SpatialAggregateParameters parameters, int? srs, CancellationToken cancellationToken)
    {
        var groupBy = parameters.GroupBy.Select(g => g.Trim()).Where(g => g.Length > 0).ToList();
        var aggregates = parameters.Aggregates
            .Where(a => a.Key.Trim().Length > 0)
            .Select(a => { var (function, field) = ParseAggregate(a.Value); return (Name: a.Key.Trim(), Function: function, Field: field); })
            .ToList();

        // one set read on demand whose source can sort by the group fields: group by group, each out as soon as it ends
        var sorted = input.Items.Count == 1 && await GisFeatureSets.CanOrderAsync(context, input.Items[0], groupBy, cancellationToken);
        while (true)
        {
            var dissolve = new GisDissolve(groupBy, aggregates, srs, parameters.Threads);
            await using var writer = await GisFeatureSets.CreateAsync(context, cancellationToken: cancellationToken);
            var progress = new GisProgress(context, "dissolved").CountInBackground(input.Items, cancellationToken);
            progress.Detail = () => sorted ? $"group {dissolve.Groups:N0}, {writer.Count:N0} done" : $"{dissolve.Groups:N0} group(s)";
            progress.Phase(sorted ? $"Waiting for the data source to sort by {string.Join(", ", groupBy)}" : "Reading the features");
            dissolve.Uniting = progress.Phase;
            try
            {
                await foreach (var feature in input.RawFeaturesAsync(sorted ? groupBy : null, cancellationToken))
                {
                    if (progress.Count == 0)
                    {
                        progress.Phase(sorted ? "Reading group by group" : "Reading the features");
                    }
                    progress.Step();
                    if (!sorted)
                    {
                        dissolve.Add(feature.Properties, feature.Id, feature.Wkb);
                    }
                    else if (dissolve.AddSorted(feature.Properties, feature.Id, feature.Wkb) is { } ended)
                    {
                        writer.Add(ended);
                    }
                }
            }
            catch (GisDissolve.OutOfOrderException)
            {
                context.Logger.LogInformation("The data source sorts the group values differently than they compare (e.g. without case); reading again without sorting");
                sorted = false;
                continue;
            }

            progress.Phase(sorted ? "Uniting the last group" : $"Uniting the {dissolve.Groups:N0} group(s)");
            foreach (var feature in dissolve.Finish())
            {
                writer.Add(feature);
            }
            progress.Done();
            context.Logger.LogInformation("{Groups:N0} group(s), {Features:N0} with a geometry", dissolve.Groups, writer.Count);
            return await writer.CompleteAsync(cancellationToken);
        }
    }

    /// <summary>The operations other than dissolve: new geometries, each with its properties.</summary>
    static private List<(IGeometry2D? Geometry, JsonObject Properties)> Compute(List<(PipeItem Item, IGeometry2D Geometry)> features, SpatialAggregateParameters parameters,
        int? srs, IPipeNodeContext context)
    {
        var factory = GisSpatial.Factory;
        switch (parameters.Operation)
        {
            case GisAggregateOperation.UnionAll:
                return features.Count == 0 ? [] : [(features.Select(f => f.Geometry).UnionAll(factory: factory), new JsonObject())];
            case GisAggregateOperation.Voronoi:
                return Voronoi(features, Clip(parameters, srs));
            case GisAggregateOperation.Delaunay:
                return features.Count == 0 ? []
                    : GisSpatial.MultiPoint(features.SelectMany(f => GisSpatial.Coordinates(f.Geometry))).DelaunayTriangles(factory)
                        .Select(triangle => ((IGeometry2D?)triangle, new JsonObject())).ToList();
            case GisAggregateOperation.ConvexHull:
                return features.Count == 0 ? []
                    : [(GisSpatial.MultiPoint(features.SelectMany(f => GisSpatial.Coordinates(f.Geometry))).ConvexHull(factory), new JsonObject())];
            case GisAggregateOperation.ConcaveHull:
                return features.Count == 0 ? []
                    : [(GisSpatial.MultiPoint(features.SelectMany(f => GisSpatial.Coordinates(f.Geometry))).ConcaveHullByRatio(parameters.EdgeLengthRatio, factory: factory), new JsonObject())];
            case GisAggregateOperation.LineMerge:
                var lines = features.Select(f => f.Geometry).OfType<IPolyline2D>().ToList();
                return lines.Count == 0 ? [] : [(lines.UnionAll(factory: factory).LineMerge(factory: factory), new JsonObject())];
            case GisAggregateOperation.Polygonize:
                var boundaries = features.Select(f => f.Geometry).OfType<IPolyline2D>().ToList();
                if (boundaries.Count == 0)
                {
                    return [];
                }
                // the union nodes the lines where they cross, so enclosed areas are found
                var noded = (IPolyline2D)boundaries.UnionAll(factory: factory);
                var polygons = noded.Polygonize(factory);
                context.Logger.LogInformation("{Polygons} polygon(s) enclosed by {Lines} line(s)", polygons.Count, boundaries.Count);
                return polygons.Select(polygon => ((IGeometry2D?)polygon, new JsonObject())).ToList();
            case GisAggregateOperation.Overlay:
                return Overlay(features, parameters, context);
            default:
                throw new PipeException($"Unknown operation {parameters.Operation}");
        }
    }

    /// <summary>
    /// Overlay areas (ADR 0014): per group, every piece covered by a different set of polygons, with overlaps, ids and the
    /// properties chosen; the group values come first. Lines and points go nowhere.
    /// </summary>
    static private List<(IGeometry2D? Geometry, JsonObject Properties)> Overlay(List<(PipeItem Item, IGeometry2D Geometry)> features,
        SpatialAggregateParameters parameters, IPipeNodeContext context)
    {
        var groupBy = parameters.GroupBy.Select(g => g.Trim()).Where(g => g.Length > 0).ToList();
        var polygons = features.Where(f => f.Geometry is IPolygon2D).ToList();
        if (polygons.Count < features.Count)
        {
            context.Logger.LogWarning("Overlay: {Count:N0} feature(s) without a polygon left out", features.Count - polygons.Count);
        }

        var groups = new Dictionary<string, (JsonObject Values, List<(PipeItem Item, IGeometry2D Geometry)> Members)>();
        foreach (var feature in polygons)
        {
            var properties = feature.Item.Json["properties"] as JsonObject;
            var values = new JsonObject();
            foreach (var name in groupBy)
            {
                values[name] = properties?[name]?.DeepClone();
            }
            var key = values.ToJsonString();
            if (!groups.TryGetValue(key, out var group))
            {
                groups[key] = group = (values, new List<(PipeItem, IGeometry2D)>());
            }
            group.Members.Add(feature);
        }

        var result = new List<(IGeometry2D? Geometry, JsonObject Properties)>();
        foreach (var (values, members) in groups.Values)
        {
            if (members.Count > parameters.MaxFeatures)
            {
                throw new PipeException($"Overlay: {members.Count:N0} polygons in one group, more than Max features ({parameters.MaxFeatures:N0}); overlay per group (Group by) or raise it");
            }
            var pieces = GisOverlay.Overlay(members.Select(m => (IPolygon2D?)m.Geometry).ToList(), parameters.Gaps,
                parameters.GridSize is > 0 ? parameters.GridSize : null, GisSpatial.Factory, CancellationToken.None);
            foreach (var piece in pieces)
            {
                var properties = (JsonObject)values.DeepClone();
                if (parameters.OverlayProperties == GisOverlayProperties.First && !piece.Gap
                    && members[piece.Sources[0]].Item.Json["properties"] is JsonObject first)
                {
                    foreach (var (name, value) in first)
                    {
                        properties[name] = value?.DeepClone();
                    }
                }
                properties["overlaps"] = piece.Overlaps;
                properties["ids"] = new JsonArray(piece.Sources.Select(s => members[s].Item.Json["id"]?.DeepClone()).ToArray());
                if (parameters.OverlayProperties == GisOverlayProperties.List)
                {
                    properties["sources"] = new JsonArray(piece.Gap ? [] : piece.Sources.Select(s => (JsonNode)new JsonObject
                    {
                        ["id"] = members[s].Item.Json["id"]?.DeepClone(),
                        ["properties"] = members[s].Item.Json["properties"]?.DeepClone() ?? new JsonObject()
                    }).ToArray());
                }
                result.Add((piece.Geometry, properties));
            }
        }
        context.Logger.LogInformation("Overlay: {Pieces:N0} piece(s) of {Polygons:N0} polygon(s) in {Groups:N0} group(s)", result.Count, polygons.Count, groups.Count);
        return result;
    }

    /// <summary>
    /// Node lines and Snap together (ADR 0011): per input feature its geometries in input order, the index of the feature,
    /// the part (from 1) and the number of parts. A geometry that didn't change is the same object.
    /// </summary>
    static private IEnumerable<(int Index, IGeometry2D? Geometry, int Part, int Count)> Rework(IReadOnlyList<IGeometry2D?> geometries,
        SpatialAggregateParameters parameters, int? srs, IPipeNodeContext context, CancellationToken cancellationToken)
    {
        var factory = GisSpatial.Factory;
        if (parameters.Tolerance > 0)
        {
            GisSpatial.RequireProjected(srs, "Tolerance");
        }

        if (parameters.Operation == GisAggregateOperation.SnapTogether)
        {
            if (parameters.Tolerance <= 0)
            {
                throw new PipeException("Snap together needs a Tolerance, how far a geometry may move, e.g. 0.05");
            }
            var snapped = GisNoding.SnapTogether(geometries, parameters.Tolerance,
                parameters.SnapTo == GisSnapTo.Ends ? SnapMode.Ends : SnapMode.Vertices,
                parameters.SnapEnds switch
                {
                    GisSnapEnds.Extend => SnapEnds.Extend,
                    GisSnapEnds.ExtendOrNearest => SnapEnds.ExtendOrNearest,
                    _ => SnapEnds.Nearest
                }, factory, cancellationToken);
            var moved = 0;
            for (var i = 0; i < geometries.Count; i++)
            {
                var same = snapped[i] is null || geometries[i] is null || snapped[i]!.EqualsExact(geometries[i]!);
                if (!same)
                {
                    moved++;
                }
                yield return (i, same ? geometries[i] : snapped[i], 1, 1);
            }
            context.Logger.LogInformation("{Moved:N0} of {Count:N0} geometries snapped", moved, geometries.Count);
            yield break;
        }

        var noded = GisNoding.NodeLines(geometries, parameters.Tolerance, factory, cancellationToken);
        var split = 0;
        for (var i = 0; i < noded.Count; i++)
        {
            var pieces = noded[i];
            if (pieces.Count == 0)
            {
                // no geometry: the item goes through
                yield return (i, geometries[i], 1, 1);
                continue;
            }
            if (pieces.Count > 1)
            {
                split++;
            }
            for (var p = 0; p < pieces.Count; p++)
            {
                yield return (i, pieces.Count == 1 && pieces[0].EqualsExact(geometries[i]!) ? geometries[i] : pieces[p], p + 1, pieces.Count);
            }
        }
        context.Logger.LogInformation("{Split:N0} of {Count:N0} lines split", split, geometries.Count);
    }

    static private List<PipeItem> Dissolve(IReadOnlyList<PipeItem> items, SpatialAggregateParameters parameters, int? srs, CancellationToken cancellationToken)
    {
        var groupBy = parameters.GroupBy.Select(g => g.Trim()).Where(g => g.Length > 0).ToList();
        var aggregates = parameters.Aggregates
            .Where(a => a.Key.Trim().Length > 0)
            .Select(a => (Name: a.Key.Trim(), Aggregate: ParseAggregate(a.Value)))
            .ToList();

        var output = new List<PipeItem>();
        foreach (var group in items.GroupBy(item => string.Join("\u001f", groupBy.Select(g => Value(item, g)?.ToJsonString() ?? "null"))))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var members = group.ToList();
            var properties = new JsonObject();
            foreach (var field in groupBy)
            {
                properties[field] = Value(members[0], field)?.DeepClone();
            }
            foreach (var (name, (function, field)) in aggregates)
            {
                properties[name] = Aggregate(function, field, members);
            }

            var geometries = members.Select(GisSpatial.Geometry).OfType<IGeometry2D>().ToList();
            var geometry = geometries.Count == 0 ? null : geometries.UnionAll(factory: GisSpatial.Factory);
            output.Add(GisSpatial.Feature(geometry, properties, srs));
        }
        return output;
    }

    // a property of the item; "id" is the object id of the item when it has no property of that name
    static private JsonNode? Value(PipeItem item, string field)
        => GisSpatial.Properties(item)[field] ?? (field.Equals("id", StringComparison.OrdinalIgnoreCase) ? item.Json["id"] : null);

    static internal (string Function, string? Field) ParseAggregate(string text)
    {
        var match = AggregatePattern.Match(text ?? "");
        var function = match.Groups["function"].Value.ToLowerInvariant();
        var field = match.Groups["field"].Success && match.Groups["field"].Value.Length > 0 ? match.Groups["field"].Value : null;
        if (!match.Success || function is not ("count" or "sum" or "min" or "max" or "avg" or "first" or "list"))
        {
            throw new PipeException($"Unknown aggregate '{text}'; use count, sum(field), min(field), max(field), avg(field), first(field) or list(field)");
        }
        if (field is null && function != "count")
        {
            throw new PipeException($"The aggregate '{text}' needs a field, e.g. {function}(length)");
        }
        return (function, field);
    }

    static private JsonNode? Aggregate(string function, string? field, List<PipeItem> members)
    {
        var values = field is null ? [] : members.Select(m => Value(m, field)).ToList();
        var numbers = values.Select(Number).OfType<double>().ToList();
        return function switch
        {
            "count" => field is null ? members.Count : values.Count(v => v is not null),
            "sum" => numbers.Sum(),
            "min" => numbers.Count > 0 ? numbers.Min() : null,
            "max" => numbers.Count > 0 ? numbers.Max() : null,
            "avg" => numbers.Count > 0 ? numbers.Average() : null,
            "first" => values.FirstOrDefault(v => v is not null)?.DeepClone(),
            _ => new JsonArray(values.Select(v => v?.DeepClone()).ToArray())
        };
    }

    static internal double? Number(JsonNode? value)
        => value is JsonValue v && double.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    // the clip polygon of Voronoi: a polygon or a bounding box in the srs of the items
    static private IPolygon2D? Clip(SpatialAggregateParameters parameters, int? srs)
    {
        var node = parameters.ClipGeometry;
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            node = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
        }
        if (node is null)
        {
            return null;
        }

        if (GisSpatialReferences.ToEpsg(parameters.ClipSrs) is { } clipSrs && srs is { } itemsSrs && clipSrs != itemsSrs)
        {
            throw new PipeException($"The clip geometry is in EPSG:{clipSrs}, the items in EPSG:{itemsSrs}; project one of them first");
        }

        if (node is JsonArray bbox)
        {
            if (bbox.Count != 4 || bbox.Any(v => v is not JsonValue number || !number.TryGetValue<double>(out _)))
            {
                throw new PipeException("A bounding box needs four numbers: [minx, miny, maxx, maxy]");
            }
            var b = bbox.Select(v => v!.GetValue<double>()).ToArray();
            node = new JsonObject
            {
                ["type"] = "Polygon",
                ["coordinates"] = new JsonArray(new JsonArray(
                    new JsonArray(b[0], b[1]), new JsonArray(b[2], b[1]), new JsonArray(b[2], b[3]), new JsonArray(b[0], b[3]), new JsonArray(b[0], b[1])))
            };
        }
        if (node is JsonObject feature && feature["type"]?.ToString() == "Feature")
        {
            // a feature item brings its own srs
            if (GisSpatialReferences.ToEpsg(feature["srs"]) is { } featureSrs && srs is { } itemsSrs2 && featureSrs != itemsSrs2)
            {
                throw new PipeException($"The clip geometry is in EPSG:{featureSrs}, the items in EPSG:{itemsSrs2}; project one of them first");
            }
            node = feature["geometry"];
        }

        return GisSpatial.Geometry(node) as IPolygon2D
            ?? throw new PipeException("The clip geometry must be a polygon or a bounding box");
    }

    // the cell keeps the properties of the point (site) it belongs to
    static private List<(IGeometry2D? Geometry, JsonObject Properties)> Voronoi(List<(PipeItem Item, IGeometry2D Geometry)> features, IPolygon2D? clip)
    {
        var sites = new Dictionary<Coordinate, PipeItem>();
        foreach (var (item, geometry) in features)
        {
            if (geometry is not IPoint2D point)
            {
                throw new PipeException("Voronoi needs points as input, e.g. the centroids of the features");
            }
            sites.TryAdd(new Coordinate(point.X, point.Y), item);
        }
        if (sites.Count == 0)
        {
            return [];
        }

        return GisSpatial.MultiPoint(sites.Keys).VoronoiDiagram(clip, GisSpatial.Factory)
            .Select(cell =>
            {
                var site = sites.TryGetValue(new Coordinate(cell.Site.X, cell.Site.Y), out var item) ? item : null;
                return ((IGeometry2D?)cell.Cell, site is null ? new JsonObject() : (JsonObject)GisSpatial.Properties(site).DeepClone());
            })
            .ToList();
    }
}

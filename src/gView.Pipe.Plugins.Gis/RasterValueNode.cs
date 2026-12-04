using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Plugins.Gis.FeatureSets;
using Microsoft.Extensions.Logging;
using SpatialNET;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

public enum GisRasterSource
{
    [PipeEnumValue("A Raster credential: a file, a folder of tiles or a Cloud Optimized GeoTIFF on the server")]
    Credential,

    [PipeEnumValue("A raster attached to the input item, e.g. a GeoTIFF uploaded with a form")]
    File
}

public enum GisRasterOperation
{
    [PipeEnumValue("The value under each point, e.g. the terrain height of a shaft; lines and polygons take it at their point on surface", Label = "Value at point")]
    ValueAtPoint,

    [PipeEnumValue("The values along each line: min, max, mean, start, end, ascent and descent, e.g. the height profile of a planned pipe", Label = "Line profile")]
    LineProfile,

    [PipeEnumValue("Figures over the cells inside each polygon: count, min, max, mean, sum, no data, e.g. the share of sealed ground of a parcel", Label = "Zonal statistics")]
    ZonalStatistics
}

public enum GisRasterInterpolation
{
    [PipeEnumValue("Between the four nearest cell centres, e.g. heights of a DEM")]
    Bilinear,

    [PipeEnumValue("The cell under the point, as gView's Identify; right for class rasters, e.g. land cover")]
    Nearest
}

public enum GisRasterProfile
{
    [PipeEnumValue("Only the figures of the line, e.g. height.max")]
    None,

    [PipeEnumValue("The samples as profile: [[distance, value], …] in the object, e.g. for a chart in a report")]
    Array,

    [PipeEnumValue("One point item per sample with distance and the value instead of the line, e.g. to find the lowest points with Sort and Limit")]
    Items
}

public sealed class RasterValueParameters
{
    [PipeParameter(Label = "Source", Order = 0, Expressions = false,
        Description = "Where the raster comes from: a Raster credential, or a file attached to the input item, e.g. an uploaded GeoTIFF")]
    public GisRasterSource Source { get; set; } = GisRasterSource.Credential;

    [PipeCredential(GisRasterCredential.TypeId)]
    [PipeParameter(Label = "Raster", Order = 1, Expressions = false, ShowWhen = nameof(Source), ShowWhenValues = ["credential"],
        Description = "Raster credential, e.g. the DEM of the state as a folder of tiles")]
    public string? CredentialId { get; set; }

    [PipeParameter(Label = "Attachment", Order = 1, Expressions = false, ShowWhen = nameof(Source), ShowWhenValues = ["file"],
        Description = "Attachment of the input item that holds the raster, e.g. data; .tif, .asc, .hgt or an image with a world file")]
    public string Attachment { get; set; } = GisFiles.DefaultAttachment;

    [PipeParameter(Label = "File SRS", Order = 1, Expressions = false, Advanced = true, ShowWhen = nameof(Source), ShowWhenValues = ["file"],
        Description = "EPSG code of a raster file that doesn't say its own, e.g. 31256 for an ASCII grid without .prj; 0 means as the file says")]
    public int FileSrs { get; set; }

    [PipeParameter(Label = "Band", Order = 1, Expressions = false, Advanced = true, ShowWhen = nameof(Source), ShowWhenValues = ["file"],
        Description = "The band of the file to read, from 1, e.g. 1 for a DEM. Default: 1")]
    [Range(1, 1000)]
    public int Band { get; set; } = 1;

    [PipeParameter(Label = "No data", Order = 1, Expressions = false, Advanced = true, ShowWhen = nameof(Source), ShowWhenValues = ["file"],
        Description = "The value of cells without data when the file doesn't declare it, e.g. -9999; empty: as the file says")]
    public double? NoData { get; set; }

    [PipeParameter(Label = "Operation", Order = 2, Expressions = false,
        Description = "What to read from the raster: the value at points, a profile along lines or statistics over polygons")]
    public GisRasterOperation Operation { get; set; } = GisRasterOperation.ValueAtPoint;

    [PipeParameter(Label = "Property", Order = 3, Placeholder = "value",
        Description = "The property for the result, e.g. height; a profile and statistics put an object there, e.g. height.max. Default: value")]
    public string Property { get; set; } = "value";

    [PipeParameter(Label = "Interpolation", Order = 4, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["valueAtPoint", "lineProfile"],
        Description = "Bilinear for heights between cell centres, Nearest for the cell itself, e.g. for a land cover raster")]
    public GisRasterInterpolation Interpolation { get; set; } = GisRasterInterpolation.Bilinear;

    [PipeParameter(Label = "Step", Order = 5, ShowWhen = nameof(Operation), ShowWhenValues = ["lineProfile"],
        Description = "Distance between the samples of a profile in units of the items' srs, e.g. 1 for every metre; the vertices are sampled too. Default: the cell size")]
    public double? Step { get; set; }

    [PipeParameter(Label = "Profile", Order = 6, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["lineProfile"],
        Description = "The samples too: None, Array (profile in the object) or Items (one point item per sample instead of the line)")]
    public GisRasterProfile Profile { get; set; } = GisRasterProfile.None;

    [PipeParameter(Label = "Classes", Order = 7, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["zonalStatistics"],
        Description = "Count and share of each value too, as classes, e.g. { \"1\": { \"count\": 812, \"share\": 0.43 } } for a land cover raster")]
    public bool Classes { get; set; }

    [PipeParameter(Label = "Max cells", Order = 8, Expressions = false, Advanced = true, ShowWhen = nameof(Operation), ShowWhenValues = ["zonalStatistics"],
        Description = "Most cells around one polygon; more fails before reading, e.g. a polygon over a whole country on a 1 m DEM. Default: 10,000,000")]
    [Range(1, long.MaxValue)]
    public long MaxCells { get; set; } = 10_000_000;
}

/// <summary>
/// Values of a raster for vector features (ADR 0015): the value at points, the profile along lines and statistics
/// over polygons. Rasters are read with RasterNet, from a file, a folder of tiles or a COG; nothing but the cells read
/// is held in memory.
/// </summary>
[PipeNode("e2a95c47-3f81-4b6d-9d0e-71c4b8a3f526", "Raster Value",
    Category = "GIS",
    Description = "Reads a raster for each feature: the value at a point (e.g. the terrain height of a shaft), the height profile "
                  + "of a line (min, max, ascent, descent) or statistics over the cells of a polygon (e.g. the share of each land cover class). "
                  + "The raster is a file, a folder of tiles or a Cloud Optimized GeoTIFF.")]
[PipeNodeExamples]
public sealed class RasterValueNode : IPipeNode<RasterValueParameters>, IPipeNodeTitle
{
    /// <summary>Most samples of one line: more is a Step too small for the line.</summary>
    public const int MaxSamples = 1_000_000;

    // e.g. "height (Line profile)"
    public string? GetTitle(JsonObject parameters)
        => GisNodeTitles.Of(parameters, "property", GisNodeTitles.Label(parameters, "operation", GisRasterOperation.ValueAtPoint));

    public async Task<PipeNodeResult> ExecuteAsync(IPipeNodeContext context, CancellationToken cancellationToken)
    {
        var input = GisFeatureSets.Input(context);
        using var run = new Run(context);
        try
        {
            if (input.IsSets)
            {
                var sets = GisFeatureSets.Sets(context);
                var geometryInItem = GisExpressions.MentionsGeometry(context.RawParameters);
                var progress = new GisProgress(context, "processed").CountInBackground(input.Items, cancellationToken);
                await using var writer = await GisFeatureSets.CreateAsync(context, cancellationToken: cancellationToken);
                await foreach (var (record, item, geometry) in input.RecordsAsync(geometryInItem, cancellationToken))
                {
                    progress.Step();
                    var parameters = sets.GetParameters<RasterValueParameters>(context, record, item);
                    var raster = await run.RasterAsync(parameters, input.Items.FirstOrDefault(s => s.Binary.ContainsKey(GisFiles.AttachmentName(parameters.Attachment))), cancellationToken);
                    foreach (var (result, resultGeometry) in Process(run, raster, item, geometry, parameters, cancellationToken))
                    {
                        writer.Add(GisFeature.FromItem(result, resultGeometry, useGeometry: true));
                    }
                }
                progress.Done();
                return PipeNodeResult.FromMain([await writer.CompleteAsync(cancellationToken)]);
            }

            var items = input.Items;
            var output = new List<PipeItem>();
            for (var i = 0; i < items.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var parameters = context.GetParameters<RasterValueParameters>(items[i], i);
                var raster = await run.RasterAsync(parameters, items[i], cancellationToken);
                foreach (var (result, resultGeometry) in Process(run, raster, items[i], GisSpatial.Geometry(items[i]), parameters, cancellationToken))
                {
                    result.Json["geometry"] = GisSpatial.ToJson(resultGeometry);
                    output.Add(result);
                }
            }
            return PipeNodeResult.FromMain(output);
        }
        finally
        {
            run.Report();
        }
    }

    /// <summary>The results for one feature: the feature with the property, or the samples of its profile.</summary>
    static private IEnumerable<(PipeItem Item, IGeometry2D? Geometry)> Process(Run run, GisRaster raster, PipeItem item, IGeometry2D? geometry,
        RasterValueParameters parameters, CancellationToken cancellationToken)
    {
        var property = string.IsNullOrWhiteSpace(parameters.Property) ? "value" : parameters.Property.Trim();
        var srs = GisSpatial.Srs(item);
        var result = item.Clone();
        var properties = result.Json["properties"] as JsonObject ?? new JsonObject();
        result.Json["properties"] = properties;

        if (geometry is null || GisSpatial.IsEmpty(geometry))
        {
            properties[property] = null;
            yield return (result, geometry);
            yield break;
        }

        var bilinear = parameters.Interpolation == GisRasterInterpolation.Bilinear;
        switch (parameters.Operation)
        {
            case GisRasterOperation.ValueAtPoint:
            {
                if (geometry is IMultiPoint2D)
                {
                    var values = new JsonArray();
                    foreach (var coordinate in ToRaster(GisSpatial.Coordinates(geometry).ToList(), srs, raster))
                    {
                        values.Add(run.Value(raster, coordinate, bilinear));
                    }
                    properties[property] = values;
                }
                else
                {
                    var point = geometry is IPoint2D p ? new Coordinate(p.X, p.Y) : geometry.PointOnSurface();
                    properties[property] = point is { } c ? run.Value(raster, ToRaster([c], srs, raster)[0], bilinear) : null;
                }
                yield return (result, geometry);
                yield break;
            }

            case GisRasterOperation.LineProfile:
            {
                if (geometry is not IPolyline2D line)
                {
                    run.NotLines++;
                    properties[property] = null;
                    yield return (result, geometry);
                    yield break;
                }
                GisSpatial.RequireProjected(srs, "Line profile");
                var step = parameters.Step is { } s ? s : raster.CellSize;
                if (!(step > 0) || !double.IsFinite(step))
                {
                    throw new PipeException($"Step must be greater than 0, not {step.ToString(CultureInfo.InvariantCulture)}");
                }

                var samples = Samples(line, step);
                var projected = ToRaster(samples.Select(x => x.Coordinate).ToList(), srs, raster);
                var values = new double?[samples.Count];
                for (var i = 0; i < samples.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    values[i] = run.Number(raster, projected[i], bilinear);
                }

                if (parameters.Profile == GisRasterProfile.Items)
                {
                    for (var i = 0; i < samples.Count; i++)
                    {
                        var sample = item.Clone();
                        var sampleProperties = sample.Json["properties"] as JsonObject ?? new JsonObject();
                        sample.Json["properties"] = sampleProperties;
                        sampleProperties["distance"] = samples[i].Distance;
                        sampleProperties[property] = values[i];
                        yield return (sample, GisSpatial.Point(samples[i].Coordinate));
                    }
                    yield break;
                }

                var figures = Figures(values);
                if (parameters.Profile == GisRasterProfile.Array)
                {
                    var profile = new JsonArray();
                    for (var i = 0; i < samples.Count; i++)
                    {
                        profile.Add(new JsonArray(JsonValue.Create(samples[i].Distance), values[i] is { } v ? JsonValue.Create(v) : null));
                    }
                    figures["profile"] = profile;
                }
                properties[property] = figures;
                yield return (result, geometry);
                yield break;
            }

            default:
            {
                if (geometry is not IPolygon2D)
                {
                    run.NotPolygons++;
                    properties[property] = null;
                    yield return (result, geometry);
                    yield break;
                }
                properties[property] = Zonal(raster, ToRasterGeometry(geometry, srs, raster), parameters, cancellationToken);
                yield return (result, geometry);
                yield break;
            }
        }
    }

    /// <summary>Points along a line every <paramref name="step"/> from its start, and its vertices, with their distance.</summary>
    static internal List<(double Distance, Coordinate Coordinate)> Samples(IPolyline2D line, double step)
    {
        var samples = new List<(double, Coordinate)>();
        var start = 0.0;
        for (var p = 0; p < line.PathCount; p++)
        {
            var path = line[p];
            if (path.PointCount == 0)
            {
                continue;
            }
            samples.Add((start, new Coordinate(path[0].X, path[0].Y)));
            for (var i = 1; i < path.PointCount; i++)
            {
                double ax = path[i - 1].X, ay = path[i - 1].Y, bx = path[i].X, by = path[i].Y;
                var length = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
                var end = start + length;
                // the regular samples strictly between the vertices
                for (var k = Math.Floor(start / step) + 1; k * step < end - 1e-9 * Math.Max(1, end); k++)
                {
                    var distance = k * step;
                    if (distance - start <= 1e-9 * Math.Max(1, end))
                    {
                        continue;
                    }
                    var t = (distance - start) / length;
                    samples.Add((distance, new Coordinate(ax + t * (bx - ax), ay + t * (by - ay))));
                    if (samples.Count > MaxSamples)
                    {
                        throw new PipeException($"A line gives more than {MaxSamples.ToString("N0", CultureInfo.InvariantCulture)} samples; choose a larger Step");
                    }
                }
                if (length > 0)
                {
                    samples.Add((end, new Coordinate(bx, by)));
                }
                start = end;
            }
        }
        return samples;
    }

    /// <summary>min, max, mean, start, end, ascent and descent of the samples; no data doesn't count.</summary>
    static internal JsonObject Figures(IReadOnlyList<double?> values)
    {
        double? min = null, max = null, previous = null;
        double sum = 0, ascent = 0, descent = 0;
        var count = 0;
        foreach (var value in values)
        {
            if (value is not { } v)
            {
                continue;
            }
            min = min is { } a ? Math.Min(a, v) : v;
            max = max is { } b ? Math.Max(b, v) : v;
            sum += v;
            count++;
            if (previous is { } last)
            {
                if (v > last)
                {
                    ascent += v - last;
                }
                else
                {
                    descent += last - v;
                }
            }
            previous = v;
        }
        return new JsonObject
        {
            ["min"] = min,
            ["max"] = max,
            ["mean"] = count > 0 ? sum / count : null,
            ["start"] = values.Count > 0 ? values[0] : null,
            ["end"] = values.Count > 0 ? values[^1] : null,
            ["ascent"] = count > 0 ? ascent : null,
            ["descent"] = count > 0 ? descent : null
        };
    }

    static private JsonObject Zonal(GisRaster raster, IGeometry2D? polygon, RasterValueParameters parameters, CancellationToken cancellationToken)
    {
        long count = 0, noData = 0;
        double sum = 0, min = double.PositiveInfinity, max = double.NegativeInfinity;
        var classes = parameters.Classes ? new Dictionary<double, long>() : null;

        if (polygon is IPolygon2D rings)
        {
            var list = new List<IReadOnlyList<(double X, double Y)>>();
            for (var r = 0; r < rings.RingCount; r++)
            {
                var ring = rings[r];
                var points = new List<(double, double)>(ring.PointCount);
                for (var i = 0; i < ring.PointCount; i++)
                {
                    points.Add((ring[i].X, ring[i].Y));
                }
                list.Add(points);
            }
            raster.Zonal(list, parameters.MaxCells, (state, value) =>
            {
                if (state == GisCellState.NoData)
                {
                    noData++;
                    return;
                }
                if (state != GisCellState.Value)
                {
                    return;
                }
                count++;
                sum += value;
                min = Math.Min(min, value);
                max = Math.Max(max, value);
                if (classes is not null)
                {
                    classes[value] = classes.TryGetValue(value, out var n) ? n + 1 : 1;
                    if (classes.Count > GisRaster.MaxClasses)
                    {
                        throw new PipeException($"The polygon has more than {GisRaster.MaxClasses.ToString("N0", CultureInfo.InvariantCulture)} different values; Classes is meant for class rasters, e.g. land cover");
                    }
                }
            }, cancellationToken);
        }

        var result = new JsonObject
        {
            ["count"] = count,
            ["min"] = count > 0 ? min : null,
            ["max"] = count > 0 ? max : null,
            ["mean"] = count > 0 ? sum / count : null,
            ["sum"] = sum,
            ["nodata"] = noData
        };
        if (classes is not null)
        {
            var byValue = new JsonObject();
            foreach (var (value, n) in classes.OrderBy(c => c.Key))
            {
                byValue[value.ToString("R", CultureInfo.InvariantCulture)] = new JsonObject
                {
                    ["count"] = n,
                    ["share"] = (double)n / count
                };
            }
            result["classes"] = byValue;
        }
        return result;
    }

    /// <summary>Coordinates of the item's srs in the raster's srs; unchanged when one of them is unknown.</summary>
    static private IReadOnlyList<Coordinate> ToRaster(IReadOnlyList<Coordinate> coordinates, int? srs, GisRaster raster)
    {
        if (srs is not { } from || raster.Srs is not { } to || from == to || coordinates.Count == 0)
        {
            return coordinates;
        }
        var points = GisSpatial.Factory.CreateMultiPoint(coordinates.ToArray(), null);
        var projected = GisSpatialReferences.Project2D(points, from, to);
        List<Coordinate> result = projected is null ? [] : GisSpatial.Coordinates(projected).ToList();
        return result.Count == coordinates.Count
            ? result
            : throw new PipeException($"Can't project the points from EPSG:{from} to the raster's EPSG:{to}");
    }

    static private IGeometry2D? ToRasterGeometry(IGeometry2D geometry, int? srs, GisRaster raster)
        => srs is { } from && raster.Srs is { } to && from != to ? GisSpatialReferences.Project2D(geometry, from, to) : geometry;

    /// <summary>The rasters of a run, opened once and closed at its end, and what to report.</summary>
    private sealed class Run : IDisposable
    {
        private readonly IPipeNodeContext _context;
        private readonly Dictionary<string, GisRaster> _rasters = new();
        private GisTempFolder? _temp;

        public Run(IPipeNodeContext context)
        {
            _context = context;
        }

        public long Outside { get; set; }
        public long NotLines { get; set; }
        public long NotPolygons { get; set; }

        public async Task<GisRaster> RasterAsync(RasterValueParameters parameters, PipeItem? item, CancellationToken cancellationToken)
        {
            if (parameters.Source == GisRasterSource.File)
            {
                var name = GisFiles.AttachmentName(parameters.Attachment);
                if (item is null || !item.Binary.TryGetValue(name, out var reference))
                {
                    throw new PipeException($"The item has no attachment '{name}'"
                                            + (item?.Binary.Count > 0 ? $"; it has {string.Join(", ", item.Binary.Keys)}" : "; read a file first, e.g. with Read File or HTTP Request"));
                }
                var fileKey = $"file:{reference.Id}|{parameters.FileSrs}|{parameters.Band}|{parameters.NoData}";
                if (_rasters.TryGetValue(fileKey, out var opened))
                {
                    return opened;
                }

                _temp ??= new GisTempFolder(_context.ExecutionId);
                var path = Path.Combine(_temp.NewFolder(), GisFiles.SafeFileName(reference.FileName, "raster"));
                await using (var source = await _context.BinaryStore.OpenReadAsync(reference, cancellationToken))
                await using (var file = File.Create(path))
                {
                    await source.CopyToAsync(file, cancellationToken);
                }
                return _rasters[fileKey] = Opened(GisRaster.Open(path, null, parameters.FileSrs > 0 ? parameters.FileSrs : null,
                    parameters.Band, parameters.NoData, cancellationToken), Path.GetFileName(path));
            }

            if (string.IsNullOrEmpty(parameters.CredentialId))
            {
                throw new PipeException("Select a raster");
            }
            var key = $"credential:{parameters.CredentialId}";
            if (_rasters.TryGetValue(key, out var raster))
            {
                return raster;
            }
            var credential = await _context.GetCredentialAsync<GisRasterCredential>(parameters.CredentialId, cancellationToken);
            var credentialPath = credential.CheckedPath();
            return _rasters[key] = Opened(GisRaster.Open(credentialPath, credential.Pattern, credential.Srs is > 0 ? credential.Srs : null,
                credential.Band, credential.NoData, cancellationToken), credentialPath);
        }

        private GisRaster Opened(GisRaster raster, string name)
        {
            if (raster.Skipped.Count > 0)
            {
                _context.Logger.LogWarning("Raster Value: {Count} tile(s) of {Raster} left out: {Tiles}", raster.Skipped.Count, name,
                    string.Join("; ", raster.Skipped.Take(20)) + (raster.Skipped.Count > 20 ? "; …" : ""));
            }
            if (raster.Srs is null)
            {
                _context.Logger.LogWarning("Raster Value: {Raster} has no srs, the items are taken as in its coordinates; set Srs of the credential", name);
            }
            return raster;
        }

        public double? Number(GisRaster raster, Coordinate coordinate, bool bilinear)
        {
            var (state, value) = raster.Value(coordinate.X, coordinate.Y, bilinear);
            if (state == GisCellState.Outside)
            {
                Outside++;
            }
            return state == GisCellState.Value ? value : null;
        }

        public JsonNode? Value(GisRaster raster, Coordinate coordinate, bool bilinear)
            => Number(raster, coordinate, bilinear) is { } value ? JsonValue.Create(value) : null;

        public void Report()
        {
            if (Outside > 0)
            {
                _context.Logger.LogWarning("Raster Value: {Count:N0} point(s) outside the raster, their value is null", Outside);
            }
            if (NotLines > 0)
            {
                _context.Logger.LogWarning("Raster Value: {Count:N0} feature(s) are no lines, Line profile gave null", NotLines);
            }
            if (NotPolygons > 0)
            {
                _context.Logger.LogWarning("Raster Value: {Count:N0} feature(s) are no polygons, Zonal statistics gave null", NotPolygons);
            }
        }

        public void Dispose()
        {
            foreach (var raster in _rasters.Values)
            {
                raster.Dispose();
            }
            _rasters.Clear();
            _temp?.Dispose();
        }
    }
}

using gView.Framework.Geometry.Tiling;
using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using Microsoft.Extensions.Logging;
using SpatialNET;
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

public enum GisTileOrientation
{
    [PipeEnumValue("Rows counted down from the upper left corner, as in web maps; compact caches are always upper left", Label = "Upper left")]
    UpperLeft,

    [PipeEnumValue("Rows counted up from the lower left corner, as in older gView clients", Label = "Lower left")]
    LowerLeft
}

public enum GisTileCacheFormat
{
    [PipeEnumValue("Bundles of 128 × 128 tiles in one file, rendered and dropped as a whole")]
    Compact,

    [PipeEnumValue("One file per tile, e.g. for clients that read the folders directly")]
    Explicit
}

public enum GisTileImageFormat
{
    [PipeEnumValue("PNG if the cache has it, else JPEG")]
    Default,

    [PipeEnumValue("PNG tiles")]
    Png,

    [PipeEnumValue("JPEG tiles", Label = "JPEG")]
    Jpg
}

public enum GisTileArea
{
    [PipeEnumValue("The tiles the geometries of the items touch, e.g. the parcels changed today", Label = "Items")]
    Items,

    [PipeEnumValue("The tiles of a box (Bbox), e.g. a district")]
    Bbox,

    [PipeEnumValue("The whole extent of the cache; mind Max tiles", Label = "Whole cache")]
    WholeCache
}

public enum GisTileAction
{
    [PipeEnumValue("Renders what isn't cached yet; cached tiles stay as they are", Label = "Render missing")]
    RenderMissing,

    [PipeEnumValue("Drops the tiles (a compact cache: their bundles) and renders them again, e.g. after the data changed")]
    Refresh,

    [PipeEnumValue("Only drops the tiles (bundles); the server renders them when they are asked for, if it renders on the fly", Label = "Invalidate only")]
    InvalidateOnly
}

public sealed class SeedTileCacheParameters
{
    [Required, PipeCredential(GisServerCredential.TypeId)]
    [PipeParameter(Label = "Server", Order = 1, Expressions = false, Description = "gView Server credential: a client with the access TileCache on the service")]
    public string? CredentialId { get; set; }

    [Required, PipeParameter(Label = "Service", Order = 2, Expressions = false, Placeholder = "basemap",
        Description = "The map service with the tile cache, with its folder if it has one, e.g. basemap or cadastre/parcels")]
    public string Service { get; set; } = "";

    [PipeParameter(Label = "Srs", Order = 3, Expressions = false, Placeholder = "3857",
        Description = "EPSG code of the cache to seed, e.g. 3857; empty: the first srs of the cache")]
    public int? Srs { get; set; }

    [PipeParameter(Label = "Orientation", Order = 4, Expressions = false, Description = "The tile grid: upper left (default) or lower left")]
    public GisTileOrientation Orientation { get; set; } = GisTileOrientation.UpperLeft;

    [PipeParameter(Label = "Cache format", Order = 5, Expressions = false, Description = "Compact bundles (default) or one file per tile")]
    public GisTileCacheFormat CacheFormat { get; set; } = GisTileCacheFormat.Compact;

    [PipeParameter(Label = "Image format", Order = 6, Expressions = false, Description = "PNG or JPEG tiles; Default takes PNG if the cache has it")]
    public GisTileImageFormat ImageFormat { get; set; } = GisTileImageFormat.Default;

    [PipeParameter(Label = "Min scale", Order = 7, Expressions = false, Placeholder = "500",
        Description = "Only scales from this denominator on, e.g. 500 for 1:500 and smaller; empty: from the largest scale of the cache")]
    public double? MinScale { get; set; }

    [PipeParameter(Label = "Max scale", Order = 8, Expressions = false, Placeholder = "50000",
        Description = "Only scales up to this denominator, e.g. 50000 for up to 1:50000; empty: down to the smallest scale of the cache")]
    public double? MaxScale { get; set; }

    [PipeParameter(Label = "Area", Order = 9, Expressions = false, Description = "Which tiles: those the items touch, a box or the whole cache")]
    public GisTileArea Area { get; set; } = GisTileArea.Items;

    [PipeParameter(Label = "Bbox", Order = 10, Expressions = false, ShowWhen = nameof(Area), ShowWhenValues = ["bbox"], Placeholder = "-30000,200000,-20000,210000",
        Description = "The box in the srs of the cache: minx,miny,maxx,maxy, e.g. -30000,200000,-20000,210000")]
    public string Bbox { get; set; } = "";

    [PipeParameter(Label = "Margin (tiles)", Order = 11, Expressions = false, ShowWhen = nameof(Area), ShowWhenValues = ["items"],
        Description = "Tiles around the geometries that count too, e.g. 1 so symbols and labels reaching over the edge are refreshed")]
    [Range(0, 16)]
    public int Margin { get; set; } = 1;

    [PipeParameter(Label = "Action", Order = 12, Expressions = false, Description = "Render what is missing, refresh (drop and render) or only drop")]
    public GisTileAction Action { get; set; } = GisTileAction.Refresh;

    [PipeParameter(Label = "Parallel requests", Order = 13, Expressions = false, Advanced = true,
        Description = "Requests that gView Server works on at the same time, e.g. 2; more is faster and loads the server more")]
    [Range(1, 16)]
    public int ParallelRequests { get; set; } = 2;

    [PipeParameter(Label = "Max tiles", Order = 14, Expressions = false, Advanced = true,
        Description = "The node fails before the first request if more tiles are touched, e.g. by a forgotten filter; raise it for a large area")]
    [Range(1, 100_000_000)]
    public long MaxTiles { get; set; } = 100_000;
}

[PipeNode("a6f0c2d9-4b17-4e8a-9c35-d27e81b4f6a0", "Seed Tile Cache",
    Category = "GIS",
    Description = "Renders, refreshes or drops the tiles of a tile cache of gView Server that the geometries of the items touch, "
                  + "a box or the whole cache, e.g. after the parcels of a district changed. One item with the counts.")]
[PipeNodeExamples]
public sealed class SeedTileCacheNode(IGisServerConnector connector) : IPipeNode<SeedTileCacheParameters>
{
    public const int MaxErrors = 20;

    /// <summary>One request of the plan: a compact bundle or an explicit tile (Render) or a run of tiles (Invalidate).</summary>
    internal sealed record Unit(double Scale, int Row0, int Row1, int Col0, int Col1);

    public async Task<PipeNodeResult> ExecuteAsync(IPipeNodeContext context, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var items = context.GetInput();
        var parameters = context.GetParameters<SeedTileCacheParameters>(items.Count > 0 ? items[0] : null);
        if (string.IsNullOrEmpty(parameters.CredentialId))
        {
            throw new PipeException("Select a gView Server");
        }
        if (string.IsNullOrWhiteSpace(parameters.Service))
        {
            throw new PipeException("Enter the map service with the tile cache, e.g. basemap");
        }
        var service = parameters.Service.Trim();
        var credential = await context.GetCredentialAsync<GisServerCredential>(parameters.CredentialId, cancellationToken);
        var cache = await connector.GetTileCacheAsync(credential, service, cancellationToken);

        var epsg = parameters.Srs ?? cache.EpsgCodes.FirstOrDefault();
        if (!cache.EpsgCodes.Contains(epsg))
        {
            throw new PipeException($"The tile cache of '{service}' has no EPSG:{epsg}; it has {string.Join(", ", cache.EpsgCodes.Select(e => $"EPSG:{e}"))}");
        }
        var compact = parameters.CacheFormat == GisTileCacheFormat.Compact;
        var orientation = parameters.Orientation == GisTileOrientation.UpperLeft ? GridOrientation.UpperLeft : GridOrientation.LowerLeft;
        if (compact && orientation != GridOrientation.UpperLeft)
        {
            throw new PipeException("A compact tile cache is always upper left");
        }
        if (orientation == GridOrientation.UpperLeft ? !cache.UpperLeft : !cache.LowerLeft)
        {
            throw new PipeException($"The tile cache of '{service}' has no {(orientation == GridOrientation.UpperLeft ? "upper" : "lower")} left grid");
        }
        var format = parameters.ImageFormat switch
        {
            GisTileImageFormat.Png => "png",
            GisTileImageFormat.Jpg => "jpg",
            _ => cache.Png ? "png" : "jpg"
        };
        if (format == "png" ? !cache.Png : !cache.Jpg)
        {
            throw new PipeException($"The tile cache of '{service}' has no {format.ToUpperInvariant()} tiles");
        }
        var scales = cache.Scales
            .Where(s => (parameters.MinScale is not { } min || s >= min * (1 - 1e-9)) && (parameters.MaxScale is not { } max || s <= max * (1 + 1e-9)))
            .ToList();
        if (scales.Count == 0)
        {
            throw new PipeException($"No scale of the cache lies between {parameters.MinScale} and {parameters.MaxScale}; it has {string.Join(", ", cache.Scales.Select(s => "1:" + GisTiles.ScaleText(s)))}");
        }

        // all tiles first: too many fail before the first request
        var plan = Plan(cache, epsg, orientation, scales, parameters, Geometries(items, epsg));
        var tiles = plan.Sum(p => (long)p.Tiles.Count);
        context.Logger.LogInformation("Seed Tile Cache {Service} EPSG:{Epsg}, {Action}: {Tiles:N0} tile(s) in {Scales} scale(s)",
            service, epsg, parameters.Action, tiles, plan.Count(p => p.Tiles.Count > 0));

        var orientationText = orientation == GridOrientation.UpperLeft ? "ul" : "ll";
        var formatText = compact ? "compact" : "explicit";
        var counts = new Counts();

        if (tiles > 0 && parameters.Action != GisTileAction.RenderMissing)
        {
            var units = plan.SelectMany(p => compact ? Bundles(p) : Runs(p)).ToList();
            await RunAsync(context, units, parameters.ParallelRequests, counts, "Invalidate", async unit =>
            {
                var answer = await connector.TileRequestAsync(credential, service,
                    $"invalidate/{formatText}/{orientationText}/{epsg}/{GisTiles.ScaleText(unit.Scale)}/{Range(unit.Row0, unit.Row1)}/{Range(unit.Col0, unit.Col1)}.{format}",
                    cancellationToken);
                var (deleted, busy) = Invalidated(answer);
                Interlocked.Add(ref counts.Invalidated, deleted);
                Interlocked.Add(ref counts.Busy, busy);
                if (busy > 0)
                {
                    counts.Skip.TryAdd(unit, true);
                }
            }, cancellationToken);
        }

        if (tiles > 0 && parameters.Action != GisTileAction.InvalidateOnly)
        {
            await connector.TileRequestAsync(credential, service, $"init/{formatText}/{orientationText}/{epsg}/{format}", cancellationToken);
            var units = plan.SelectMany(p => compact ? Bundles(p) : p.Tiles.Select(t => new Unit(p.Scale, t.Row, t.Row, t.Col, t.Col)))
                // a bundle another request renders right now is left to it
                .Where(u => !counts.Skip.ContainsKey(u))
                .ToList();
            await RunAsync(context, units, parameters.ParallelRequests, counts, "Render", async unit =>
            {
                // a refreshed bundle was dropped as a whole: render all of it, not only the tiles touched
                var bounding = compact && parameters.Action == GisTileAction.RenderMissing
                    ? $"/{unit.Row0}|{unit.Row1 + 1}|{unit.Col0}|{unit.Col1 + 1}"
                    : "";
                await connector.TileRequestAsync(credential, service,
                    $"tile:render/{formatText}/{orientationText}/{epsg}/{GisTiles.ScaleText(unit.Scale)}/{unit.Row0}/{unit.Col0}.{format}{bounding}",
                    cancellationToken);
                Interlocked.Increment(ref counts.Rendered);
            }, cancellationToken);
        }

        var result = new JsonObject
        {
            ["service"] = service,
            ["srs"] = epsg,
            ["action"] = JsonValue.Create(parameters.Action switch
            {
                GisTileAction.RenderMissing => "renderMissing",
                GisTileAction.InvalidateOnly => "invalidateOnly",
                _ => "refresh"
            }),
            ["cacheFormat"] = formatText,
            ["scales"] = new JsonArray(plan.Where(p => p.Tiles.Count > 0).Select(p => (JsonNode)JsonValue.Create(p.Scale)).ToArray()),
            ["tiles"] = tiles,
            ["rendered"] = counts.Rendered,
            ["renderedUnit"] = compact ? "bundle" : "tile",
            ["invalidated"] = counts.Invalidated,
            ["busy"] = counts.Busy,
            ["failed"] = counts.Failed,
            ["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1)
        };
        if (!counts.Errors.IsEmpty)
        {
            result["errors"] = new JsonArray(counts.Errors.Take(MaxErrors).Select(e => (JsonNode)JsonValue.Create(e)).ToArray());
        }
        if (counts.Failed > 0)
        {
            throw new PipeException($"{counts.Failed:N0} request(s) of the tile cache failed, e.g. {counts.Errors.FirstOrDefault()}");
        }
        return PipeNodeResult.FromMain([new PipeItem(result)]);
    }

    static private List<IGeometry2D> Geometries(IReadOnlyList<PipeItem> items, int epsg)
    {
        var geometries = new List<IGeometry2D>();
        foreach (var item in items)
        {
            if (GisSpatial.Geometry(item) is not { } geometry || GisSpatial.IsEmpty(geometry))
            {
                continue;
            }
            var from = GisSpatial.Srs(item) ?? epsg;
            geometries.Add(from == epsg ? geometry : GisSpatialReferences.Project2D(geometry, from, epsg)
                ?? throw new PipeException($"A geometry can't be projected from EPSG:{from} to EPSG:{epsg}"));
        }
        return geometries;
    }

    static internal List<GisTiles.ScaleTiles> Plan(GisTileCache cache, int epsg, GridOrientation orientation, IReadOnlyList<double> scales,
        SeedTileCacheParameters parameters, IReadOnlyList<IGeometry2D> geometries)
    {
        double[]? box = parameters.Area switch
        {
            GisTileArea.Bbox => RenderMapNode.Box(parameters.Bbox),
            GisTileArea.WholeCache => cache.Extents.TryGetValue(epsg, out var extent) ? extent
                : throw new PipeException($"The tile cache has no extent for EPSG:{epsg}"),
            _ => null
        };
        var plan = new List<GisTiles.ScaleTiles>();
        long total = 0;
        foreach (var scale in scales)
        {
            HashSet<GisTiles.Tile> tiles;
            if (box is null)
            {
                try
                {
                    tiles = GisTiles.Touched(cache, epsg, orientation, scale, geometries, parameters.Margin, parameters.MaxTiles - total);
                }
                catch (GisTiles.TooManyTilesException)
                {
                    throw TooMany(parameters);
                }
            }
            else
            {
                tiles = [];
                if (GisTiles.BoxRange(cache, epsg, orientation, scale, box) is { } range)
                {
                    if (total + (long)(range.Row1 - range.Row0 + 1) * (range.Col1 - range.Col0 + 1) > parameters.MaxTiles)
                    {
                        throw TooMany(parameters);
                    }
                    for (var row = range.Row0; row <= range.Row1; row++)
                    {
                        for (var col = range.Col0; col <= range.Col1; col++)
                        {
                            tiles.Add(new GisTiles.Tile(row, col));
                        }
                    }
                }
            }
            total += tiles.Count;
            plan.Add(new GisTiles.ScaleTiles(scale, tiles));
        }
        return plan;
    }

    static private PipeException TooMany(SeedTileCacheParameters parameters)
        => new($"More than {parameters.MaxTiles:N0} tiles (Max tiles): nothing was sent; narrow the area or the scales, or raise Max tiles");

    /// <summary>Per compact bundle the range of the tiles touched in it.</summary>
    static internal IEnumerable<Unit> Bundles(GisTiles.ScaleTiles scale)
        => scale.Tiles
            .GroupBy(t => (Row: GisTiles.BundleStart(t.Row), Col: GisTiles.BundleStart(t.Col)))
            .OrderBy(g => g.Key.Row).ThenBy(g => g.Key.Col)
            .Select(g => new Unit(scale.Scale, g.Min(t => t.Row), g.Max(t => t.Row), g.Min(t => t.Col), g.Max(t => t.Col)));

    /// <summary>Explicit tiles in runs of neighbouring columns of one row: one invalidate request each.</summary>
    static internal IEnumerable<Unit> Runs(GisTiles.ScaleTiles scale)
    {
        foreach (var row in scale.Tiles.GroupBy(t => t.Row).OrderBy(g => g.Key))
        {
            var cols = row.Select(t => t.Col).Order().ToList();
            var start = cols[0];
            for (var i = 1; i <= cols.Count; i++)
            {
                if (i == cols.Count || cols[i] != cols[i - 1] + 1)
                {
                    yield return new Unit(scale.Scale, row.Key, row.Key, start, cols[i - 1]);
                    if (i < cols.Count)
                    {
                        start = cols[i];
                    }
                }
            }
        }
    }

    static private string Range(int from, int to) => from == to
        ? from.ToString(CultureInfo.InvariantCulture)
        : $"{from.ToString(CultureInfo.InvariantCulture)}-{to.ToString(CultureInfo.InvariantCulture)}";

    // {"deleted":n,"busy":m,"unit":"bundle"}; anything else is an error of the server
    static internal (long Deleted, long Busy) Invalidated(string answer)
    {
        try
        {
            if (JsonNode.Parse(answer) is JsonObject json && json["deleted"] is JsonValue deleted)
            {
                return (deleted.GetValue<long>(), json["busy"]?.GetValue<long>() ?? 0);
            }
        }
        catch (System.Text.Json.JsonException)
        {
        }
        throw new PipeException($"gView Server refused to invalidate: {(answer.Length > 300 ? answer[..300] + "…" : answer)}");
    }

    static private async Task RunAsync(IPipeNodeContext context, IReadOnlyList<Unit> units, int parallel, Counts counts, string what,
        Func<Unit, Task> run, CancellationToken cancellationToken)
    {
        var done = 0;
        await Parallel.ForEachAsync(units, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(parallel, 1, 16), CancellationToken = cancellationToken },
            async (unit, _) =>
            {
                try
                {
                    await run(unit);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Interlocked.Increment(ref counts.Failed);
                    counts.Errors.Enqueue($"{what} 1:{GisTiles.ScaleText(unit.Scale)} rows {unit.Row0}-{unit.Row1}, cols {unit.Col0}-{unit.Col1}: {ex.Message}");
                }
                var n = Interlocked.Increment(ref done);
                context.ReportProgress(new PipeNodeProgress(n, units.Count, $"{what} {n:N0} of {units.Count:N0}"));
            });
    }

    private sealed class Counts
    {
        public long Rendered, Invalidated, Busy, Failed;
        public readonly ConcurrentQueue<string> Errors = new();
        public readonly ConcurrentDictionary<Unit, bool> Skip = new();
    }
}

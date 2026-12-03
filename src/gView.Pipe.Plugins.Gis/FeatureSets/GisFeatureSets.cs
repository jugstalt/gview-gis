using gView.Framework.Core.Data;
using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Abstraction.Serialization;
using Microsoft.Extensions.Logging;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.FeatureSets;

/// <summary>
/// Feature sets (gView ADR 0006): one item that stands for many features, so millions of them never become items.
/// <c>{ type: "FeatureSet", source: "query", featureClass, srs, query }</c> is read from the data source by every node
/// that takes it; <c>{ type: "FeatureSet", source: "file", count, srs, bbox }</c> has its features in the binary
/// <c>features</c> in the binary store of the execution, which ends with the run.
/// </summary>
static internal class GisFeatureSets
{
    public const string Type = "FeatureSet";
    public const string BinaryName = "features";
    public const string MimeType = "application/x-gview-pipe-features";

    static public bool IsSet(PipeItem item) => item.Json["type"] is JsonValue type && type.TryGetValue<string>(out var text) && text == Type;

    static public string? Source(PipeItem item) => item.Json["source"]?.GetValue<string>();

    /// <summary>The set of Read Features; the where clause is the raw text of the parameter, never evaluated.</summary>
    static public PipeItem QueryItem(ReadFeaturesParameters parameters, string where, string featureClass, int? srs)
    {
        var query = JsonSerializer.SerializeToNode(parameters, PipeJson.Options)!.AsObject();
        query["where"] = where;
        query["output"] = JsonSerializer.SerializeToNode(GisReadOutput.Features, PipeJson.Options);
        return new PipeItem(new JsonObject
        {
            ["type"] = Type,
            ["source"] = "query",
            ["featureClass"] = featureClass,
            ["srs"] = srs,
            ["query"] = query
        });
    }

    /// <summary>
    /// The items of a port: plain items or feature sets, never both; a node treats several sets as one sequence.
    /// </summary>
    static public GisInput Input(IPipeNodeContext context, string port = PipePorts.Main)
    {
        var items = context.GetInput(port);
        var sets = items.Count(IsSet);
        if (sets > 0 && sets < items.Count)
        {
            throw new PipeException("The input mixes feature sets and items; turn one into the other with the Feature Set node (To items, From items)");
        }
        return new GisInput(context, items, sets > 0);
    }

    /// <summary>The common srs of sets as their items name it; an error when they differ.</summary>
    static public int? CommonSrs(IEnumerable<PipeItem> sets, string what = "The feature sets") => GisSpatial.CommonSrs(sets, what);

    /// <summary>Reads the features of a set one by one.</summary>
    /// <param name="orderBy">Fields to sort by first, e.g. the Group by of a dissolve; only for query sets.</param>
    static public async IAsyncEnumerable<GisFeature> ReadAsync(IPipeNodeContext context, PipeItem set, IReadOnlyList<string>? orderBy = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        switch (Source(set))
        {
            case "query":
                await foreach (var feature in ReadQueryAsync(context, set, orderBy, cancellationToken))
                {
                    yield return feature;
                }
                break;

            case "file":
                if (!set.Binary.TryGetValue(BinaryName, out var reference))
                {
                    throw new PipeException("The feature set has no features file; it belongs to an execution that has ended");
                }
                using (var reader = new GisFeatureFile.Reader(await context.BinaryStore.OpenReadAsync(reference, cancellationToken)))
                {
                    GisFeature? feature;
                    var count = 0L;
                    while ((feature = reader.Next()) is not null)
                    {
                        if ((++count & 1023) == 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                        }
                        yield return feature;
                    }
                }
                break;

            default:
                throw new PipeException($"Unknown feature set source '{Source(set)}'");
        }
    }

    /// <summary>Whether the data source can sort a query set by <paramref name="fields"/>: all of them are fields of its feature class.</summary>
    static public async Task<bool> CanOrderAsync(IPipeNodeContext context, PipeItem set, IReadOnlyList<string> fields, CancellationToken cancellationToken)
    {
        if (Source(set) != "query" || fields.Count == 0)
        {
            return false;
        }
        var (parameters, _) = Query(set);
        var credential = await context.GetCredentialAsync<GisDatasourceCredential>(parameters.CredentialId!, cancellationToken);
        using var dataset = await GisDatasets.OpenAsync(credential);
        var featureClass = await GisDatasets.FeatureClassAsync(dataset, parameters.FeatureClass);
        return fields.All(f => featureClass.FindField(f) is { } field && field.name.All(c => char.IsLetterOrDigit(c) || c == '_'));
    }

    static private (ReadFeaturesParameters Parameters, string Where) Query(PipeItem set)
    {
        var query = set.Json["query"] as JsonObject ?? throw new PipeException("The feature set has no query");
        var parameters = query.Deserialize<ReadFeaturesParameters>(PipeJson.Options) ?? throw new PipeException("The feature set has no query");
        parameters.Output = GisReadOutput.Features;
        if (string.IsNullOrEmpty(parameters.CredentialId))
        {
            throw new PipeException("The feature set has no data source");
        }
        return (parameters, query["where"]?.GetValue<string>() ?? "");
    }

    static private async IAsyncEnumerable<GisFeature> ReadQueryAsync(IPipeNodeContext context, PipeItem set, IReadOnlyList<string>? orderBy,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var (parameters, where) = Query(set);
        if (orderBy is { Count: > 0 })
        {
            // the order of the set comes after the one the node needs
            parameters.OrderBy = string.Join(", ", orderBy.Concat(parameters.OrderBy.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
        }

        var credential = await context.GetCredentialAsync<GisDatasourceCredential>(parameters.CredentialId!, cancellationToken);
        using var dataset = await GisDatasets.OpenAsync(credential);
        var featureClass = await GisDatasets.FeatureClassAsync(dataset, parameters.FeatureClass);
        var filter = ReadFeaturesNode.CreateFilter(featureClass, parameters, where);
        var srs = ReadFeaturesNode.Project(filter, featureClass, parameters);

        // the node logs the progress; here only what the data source does, e.g. that it sorts before the first row
        var started = Environment.TickCount64;
        context.Logger.LogInformation("Reading {FeatureClass}{Where}{Order}", featureClass.Name,
            string.IsNullOrWhiteSpace(filter.WhereClause) ? "" : $" where {filter.WhereClause}",
            string.IsNullOrWhiteSpace(parameters.OrderBy) ? "" : $", sorted by {parameters.OrderBy} (the data source sorts before the first feature)");
        using var cursor = await featureClass.GetFeatures(filter);
        IFeature? feature;
        var count = 0L;
        while (cursor is not null && (feature = await cursor.NextFeature()) is not null)
        {
            if ((++count & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            if (count == 1 && Environment.TickCount64 - started > 2000)
            {
                context.Logger.LogInformation("{FeatureClass}: the first feature came after {Seconds:N1} s", featureClass.Name, (Environment.TickCount64 - started) / 1000.0);
            }
            yield return GisFeature.FromGView(feature, featureClass, srs);
            if (parameters.Limit > 0 && count >= parameters.Limit)
            {
                break;
            }
        }
    }

    /// <summary>
    /// The number of features of the sets, for the progress of a node: a file set has it, a query set is counted by
    /// the data source with the same filter (its whole table at once when there is no filter). Null when unknown;
    /// counting never stops the node.
    /// </summary>
    static public async Task<long?> CountAsync(IPipeNodeContext context, IReadOnlyList<PipeItem> sets, CancellationToken cancellationToken)
    {
        long total = 0;
        foreach (var set in sets)
        {
            if (Source(set) == "file")
            {
                if (set.Json["count"] is not JsonValue value || !value.TryGetValue<long>(out var count))
                {
                    return null;
                }
                total += count;
                continue;
            }

            try
            {
                var (parameters, where) = Query(set);
                var credential = await context.GetCredentialAsync<GisDatasourceCredential>(parameters.CredentialId!, cancellationToken);
                using var dataset = await GisDatasets.OpenAsync(credential);
                var featureClass = await GisDatasets.FeatureClassAsync(dataset, parameters.FeatureClass);
                long count;
                if (string.IsNullOrWhiteSpace(where) && string.IsNullOrWhiteSpace(parameters.MatchField) && parameters.SpatialFilter == GisSpatialFilter.None)
                {
                    count = await featureClass.CountFeatures();
                }
                else
                {
                    parameters.Output = GisReadOutput.Count;
                    var filter = ReadFeaturesNode.CreateFilter(featureClass, parameters, where);
                    count = 0;
                    using var cursor = await featureClass.GetFeatures(filter);
                    while (cursor is not null && await cursor.NextFeature() is not null)
                    {
                        if ((++count & 4095) == 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                        }
                    }
                }
                if (count < 0)
                {
                    return null;
                }
                total += parameters.Limit > 0 ? Math.Min(count, parameters.Limit) : count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                context.Logger.LogDebug(ex, "The features of the set could not be counted");
                return null;
            }
        }
        return total;
    }

    /// <summary>
    /// The input with every set read on demand from the data source of <paramref name="credentialId"/> read into one file
    /// set first: a node that writes into the source it reads from must not hold a cursor open meanwhile (SQLite locks
    /// the file, other sources the rows being changed).
    /// </summary>
    static public async Task<GisInput> DetachAsync(IPipeNodeContext context, GisInput input, string? credentialId, CancellationToken cancellationToken)
    {
        if (!input.IsSets || !input.Items.Any(set => Source(set) == "query" && set.Json["query"]?["credentialId"]?.ToString() == credentialId))
        {
            return input;
        }

        context.Logger.LogInformation("The features come from the data source written to: they are read into the temp folder of the run first");
        await using var writer = await CreateAsync(context, PipeBinaryPlacement.File, cancellationToken);
        var progress = new GisProgress(context, "read into the temp folder").CountInBackground(input.Items, cancellationToken);
        await foreach (var feature in input.RawFeaturesAsync(cancellationToken: cancellationToken))
        {
            progress.Step();
            writer.Add(feature);
        }
        progress.Done();
        return new GisInput(context, [await writer.CompleteAsync(cancellationToken)], isSets: true);
    }

    /// <summary>A new file set in the binary store of the execution.</summary>
    static public async Task<GisFeatureSetWriter> CreateAsync(IPipeNodeContext context, PipeBinaryPlacement placement = PipeBinaryPlacement.Auto, CancellationToken cancellationToken = default)
        => new(await context.BinaryStore.CreateAsync("features.gpfs", MimeType, placement, cancellationToken));
}

/// <summary>Writes the features of a new file set.</summary>
internal sealed class GisFeatureSetWriter : IAsyncDisposable
{
    private readonly PipeBinaryWriter _binary;
    private readonly GisFeatureFile.Writer _writer;

    public GisFeatureSetWriter(PipeBinaryWriter binary)
    {
        _binary = binary;
        _writer = new GisFeatureFile.Writer(binary.Stream);
    }

    public long Count => _writer.Count;

    public void Add(GisFeature feature) => _writer.Add(feature);

    /// <summary>The set item.</summary>
    public async Task<PipeItem> CompleteAsync(CancellationToken cancellationToken = default)
    {
        _writer.Finish();
        var reference = await _binary.CompleteAsync(cancellationToken);
        var bbox = _writer.BoundingBox;
        var item = new PipeItem(new JsonObject
        {
            ["type"] = GisFeatureSets.Type,
            ["source"] = "file",
            ["count"] = _writer.Count,
            ["srs"] = _writer.Srs,
            ["bbox"] = bbox is null ? null : new JsonArray(bbox.Select(v => (JsonNode?)v).ToArray())
        });
        item.Binary[GisFeatureSets.BinaryName] = reference;
        return item;
    }

    public async ValueTask DisposeAsync()
    {
        _writer.Dispose();
        await _binary.DisposeAsync();
    }
}

/// <summary>The input of a GIS node: items, or feature sets read feature by feature.</summary>
internal sealed class GisInput
{
    private readonly IPipeNodeContext _context;

    public GisInput(IPipeNodeContext context, IReadOnlyList<PipeItem> items, bool isSets)
    {
        _context = context;
        Items = items;
        IsSets = isSets;
    }

    /// <summary>The items, or the set items.</summary>
    public IReadOnlyList<PipeItem> Items { get; }

    public bool IsSets { get; }

    /// <summary>
    /// The features of all sets one after the other, each as an item without geometry (for its properties and
    /// expressions) and its geometry; <paramref name="geometryInItem"/> also puts the geometry into the item as GeoJSON.
    /// </summary>
    public async IAsyncEnumerable<(PipeItem Item, SpatialNET.IGeometry2D? Geometry)> FeaturesAsync(bool geometryInItem = false,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var set in Items)
        {
            await foreach (var feature in GisFeatureSets.ReadAsync(_context, set, null, cancellationToken))
            {
                var geometry = feature.Geometry();
                var item = feature.ToItem(withGeometry: false);
                if (geometryInItem)
                {
                    item.Json["geometry"] = GisSpatial.ToJson(geometry);
                }
                yield return (item, geometry);
            }
        }
    }

    /// <summary>The features of all sets one after the other.</summary>
    public async IAsyncEnumerable<GisFeature> RawFeaturesAsync(IReadOnlyList<string>? orderBy = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var set in Items)
        {
            await foreach (var feature in GisFeatureSets.ReadAsync(_context, set, orderBy, cancellationToken))
            {
                yield return feature;
            }
        }
    }
}


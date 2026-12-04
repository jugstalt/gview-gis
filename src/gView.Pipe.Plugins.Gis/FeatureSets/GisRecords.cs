using gView.Framework.Core.Data;
using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Abstraction.Serialization;
using Microsoft.Extensions.Logging;
using SpatialNET.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.FeatureSets;

/// <summary>
/// Geometries of records as WKB (gview-pipe ADR 0049): GeoJSON for expressions and items, WKT as text, and the
/// bounding box of all geometries of a set as its property <c>bbox</c>.
/// </summary>
internal sealed class GisWkbConverter : IPipeRecordBinaryConverter
{
    public string Type => GisFeatureSets.WkbType;

    public JsonNode? ToJson(byte[] data) => GisSpatial.ToJson(new GisFeature { Wkb = data }.Geometry());

    public byte[]? FromJson(JsonNode? value) => GisFeature.ToWkb(GisSpatial.Geometry(value));

    public string? ToText(byte[] data) => new GisFeature { Wkb = data }.Geometry() is { } geometry ? Wkt.ToWkt(geometry, WktOptions.Default) : null;

    public IPipeRecordBinarySummary CreateSummary() => new BoundingBox();

    private sealed class BoundingBox : IPipeRecordBinarySummary
    {
        private double _minX = double.PositiveInfinity, _minY = double.PositiveInfinity, _maxX = double.NegativeInfinity, _maxY = double.NegativeInfinity;

        public IReadOnlyList<string> Keys { get; } = ["bbox"];

        public void Add(byte[] data) => GisWkb.Extend(data, ref _minX, ref _minY, ref _maxX, ref _maxY);

        public void WriteTo(JsonObject set)
            => set["bbox"] = double.IsFinite(_minX) ? new JsonArray(_minX, _minY, _maxX, _maxY) : null;
    }
}

/// <summary>
/// Reads the record sets of Read Features with the output <i>Record set (read on demand)</i> (provider <c>gis</c>):
/// the query of the set item is the parameters of the node, read from the data source by every node that takes the set.
/// Pipe hands only sets over that it made itself (signed), so the where clause can't come from other data.
/// </summary>
internal sealed class GisRecordSource : IPipeRecordSource
{
    public const string Name = "gis";

    /// <summary>How a node reads a set: sorted by fields first (a dissolve), and the set the count belongs to.</summary>
    private sealed record Reading(IReadOnlyList<string> OrderBy, PipeItem Original);

    static private readonly ConditionalWeakTable<PipeItem, Reading> Readings = new();
    static private readonly ConditionalWeakTable<PipeItem, Task<long?>> Counts = new();

    public string Provider => Name;

    /// <summary>A copy of the set that Pipe reads sorted by <paramref name="orderBy"/> first.</summary>
    static public PipeItem Ordered(PipeItem set, IReadOnlyList<string> orderBy)
    {
        var ordered = set.Clone();
        Readings.AddOrUpdate(ordered, new Reading(orderBy, set));
        return ordered;
    }

    /// <summary>The parameters of Read Features and the where clause of a set.</summary>
    static public (ReadFeaturesParameters Parameters, string Where) Query(PipeItem set)
    {
        var query = set.Json["query"] as JsonObject ?? throw new PipeException("The record set has no query");
        var parameters = query.Deserialize<ReadFeaturesParameters>(PipeJson.Options) ?? throw new PipeException("The record set has no query");
        parameters.Output = GisReadOutput.Features;
        if (string.IsNullOrEmpty(parameters.CredentialId))
        {
            throw new PipeException("The record set has no data source");
        }
        return (parameters, query["where"]?.GetValue<string>() ?? "");
    }

    public async IAsyncEnumerable<PipeRecord> ReadAsync(IPipeNodeContext context, PipeItem set, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var (parameters, where) = Query(set);
        if (Readings.TryGetValue(set, out var reading) && reading.OrderBy.Count > 0)
        {
            // the order of the set comes after the one the node needs
            parameters.OrderBy = string.Join(", ", reading.OrderBy.Concat(parameters.OrderBy.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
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
            if (++count == 1 && Environment.TickCount64 - started > 2000)
            {
                context.Logger.LogInformation("{FeatureClass}: the first feature came after {Seconds:N1} s", featureClass.Name, (Environment.TickCount64 - started) / 1000.0);
            }
            yield return GisFeature.FromGView(feature, featureClass, srs).ToRecord();
            if (parameters.Limit > 0 && count >= parameters.Limit)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Counted by the data source with the same filter (its whole table at once when there is no filter), once per set:
    /// Pipe and the progress of a GIS node ask for it both.
    /// </summary>
    public Task<long?> CountAsync(IPipeNodeContext context, PipeItem set, CancellationToken cancellationToken = default)
        => Counts.GetValue(Readings.TryGetValue(set, out var reading) ? reading.Original : set, _ => CountQueryAsync(context, set, cancellationToken));

    static private async Task<long?> CountQueryAsync(IPipeNodeContext context, PipeItem set, CancellationToken cancellationToken)
    {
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
            return parameters.Limit > 0 ? Math.Min(count, parameters.Limit) : count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            context.Logger.LogDebug(ex, "The features of the set could not be counted");
            return null;
        }
    }
}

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
/// The GIS nodes on record sets of gView.Pipe (gview-pipe ADR 0049, gView ADR 0006): one item that stands for many
/// features, so millions of them never become items. A feature is the record <c>{ type: "Feature", id, properties, srs }</c>
/// with its geometry as the binary field <c>geometry</c> of type <c>wkb</c>. Read Features makes sets read on demand
/// (provider <c>gis</c>); Pipe keeps the records of the sets the nodes write in the binary store of the run.
/// </summary>
static internal class GisFeatureSets
{
    public const string GeometryField = "geometry";
    public const string WkbType = "wkb";

    static public bool IsSet(PipeItem item) => item.Json["type"] is JsonValue type && type.TryGetValue<string>(out var text) && text == PipeRecordSets.Type;

    /// <summary>The record sets of the host; only nodes that get sets need them.</summary>
    static public IPipeRecordSets Sets(IPipeNodeContext context)
        => context.Services.GetService(typeof(IPipeRecordSets)) as IPipeRecordSets
           ?? throw new PipeException("Record sets need gView.Pipe 0.1.1 or later");

    /// <summary>The set of Read Features; the where clause is the raw text of the parameter, never evaluated.</summary>
    static public PipeItem QueryItem(IPipeNodeContext context, ReadFeaturesParameters parameters, string where, IFeatureClass featureClass, int? srs)
    {
        var query = JsonSerializer.SerializeToNode(parameters, PipeJson.Options)!.AsObject();
        query["where"] = where;
        query["output"] = JsonSerializer.SerializeToNode(GisReadOutput.Features, PipeJson.Options);
        var set = Sets(context).CreateQuerySet(GisRecordSource.Name, query, Fields(featureClass, parameters));
        set.Json["featureClass"] = featureClass.Name;
        set.Json["srs"] = srs;
        return set;
    }

    /// <summary>The schema of the records Read Features gives: id, the properties it reads, srs and geometry.</summary>
    static private List<PipeRecordField> Fields(IFeatureClass featureClass, ReadFeaturesParameters parameters)
    {
        var names = parameters.Fields.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var fields = new List<PipeRecordField> { new("id", "integer") };
        foreach (var field in featureClass.Fields?.ToEnumerable() ?? [])
        {
            if (field.type is FieldType.ID or FieldType.Shape or FieldType.GEOMETRY or FieldType.GEOGRAPHY or FieldType.binary
                || field.name.Equals(featureClass.ShapeFieldName, StringComparison.OrdinalIgnoreCase)
                || field.name.Equals(featureClass.IDFieldName, StringComparison.OrdinalIgnoreCase)
                || (names.Length > 0 && !names.Contains(field.name, StringComparer.OrdinalIgnoreCase)))
            {
                continue;
            }
            fields.Add(new($"properties.{field.name}", field.type switch
            {
                FieldType.boolean => "boolean",
                FieldType.biginteger or FieldType.integer or FieldType.smallinteger => "integer",
                FieldType.Float or FieldType.Double => "number",
                FieldType.Date => "dateTime",
                _ => "string"
            }));
        }
        fields.Add(new("srs", "integer"));
        if (parameters.ReadGeometry)
        {
            fields.Add(new(GeometryField, WkbType));
        }
        return fields;
    }

    /// <summary>
    /// The items of a port: plain items or record sets, never both; a node treats several sets as one sequence.
    /// </summary>
    static public GisInput Input(IPipeNodeContext context, string port = PipePorts.Main)
    {
        var items = context.GetInput(port);
        var sets = items.Count(IsSet);
        if (sets > 0 && sets < items.Count)
        {
            throw new PipeException("The input mixes record sets and items; turn one into the other with the Record Set node (To items, From items)");
        }
        return new GisInput(context, items, sets > 0);
    }

    /// <summary>The common srs of sets as their items name it; an error when they differ.</summary>
    static public int? CommonSrs(IEnumerable<PipeItem> sets, string what = "The record sets") => GisSpatial.CommonSrs(sets, what);

    /// <summary>Reads the features of sets one by one, one set after the other.</summary>
    /// <param name="orderBy">Fields to sort by first, e.g. the Group by of a dissolve; only for sets of Read Features.</param>
    static public async IAsyncEnumerable<GisFeature> ReadAsync(IPipeNodeContext context, IReadOnlyList<PipeItem> sets, IReadOnlyList<string>? orderBy = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (orderBy is { Count: > 0 })
        {
            sets = sets.Select(set => IsGisQuery(set) ? GisRecordSource.Ordered(set, orderBy) : set).ToList();
        }
        await foreach (var record in Sets(context).ReadAsync(context, sets, cancellationToken))
        {
            yield return GisFeature.FromRecord(record);
        }
    }

    static private bool IsGisQuery(PipeItem set) => set.Json["source"]?.ToString() == "query" && set.Json["provider"]?.ToString() == GisRecordSource.Name;

    /// <summary>Whether the data source can sort a set of Read Features by <paramref name="fields"/>: all of them are fields of its feature class.</summary>
    static public async Task<bool> CanOrderAsync(IPipeNodeContext context, PipeItem set, IReadOnlyList<string> fields, CancellationToken cancellationToken)
    {
        if (!IsGisQuery(set) || fields.Count == 0)
        {
            return false;
        }
        var (parameters, _) = GisRecordSource.Query(set);
        var credential = await context.GetCredentialAsync<GisDatasourceCredential>(parameters.CredentialId!, cancellationToken);
        using var dataset = await GisDatasets.OpenAsync(credential);
        var featureClass = await GisDatasets.FeatureClassAsync(dataset, parameters.FeatureClass);
        return fields.All(f => featureClass.FindField(f) is { } field && field.name.All(c => char.IsLetterOrDigit(c) || c == '_'));
    }

    /// <summary>
    /// The number of features of the sets, for the progress of a node: a file set has it, a set of Read Features is
    /// counted by the data source. Null when unknown; counting never stops the node.
    /// </summary>
    static public Task<long?> CountAsync(IPipeNodeContext context, IReadOnlyList<PipeItem> sets, CancellationToken cancellationToken)
        => Sets(context).CountAsync(context, sets, cancellationToken);

    /// <summary>
    /// The input with every set read on demand from the data source of <paramref name="credentialId"/> read into one file
    /// set first: a node that writes into the source it reads from must not hold a cursor open meanwhile (SQLite locks
    /// the file, other sources the rows being changed).
    /// </summary>
    static public async Task<GisInput> DetachAsync(IPipeNodeContext context, GisInput input, string? credentialId, CancellationToken cancellationToken)
    {
        if (!input.IsSets || !input.Items.Any(set => IsGisQuery(set) && set.Json["query"]?["credentialId"]?.ToString() == credentialId))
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
        => new(await Sets(context).CreateAsync(context, null, placement, cancellationToken));
}

/// <summary>Writes the features of a new file set; the srs of the set is the one all features have.</summary>
internal sealed class GisFeatureSetWriter : IAsyncDisposable
{
    private readonly IPipeRecordSetWriter _writer;
    private readonly HashSet<int> _srs = new();
    private bool _withoutSrs;

    public GisFeatureSetWriter(IPipeRecordSetWriter writer)
    {
        _writer = writer;
    }

    public long Count => _writer.Count;

    public void Add(GisFeature feature)
    {
        if (_writer.Count == 0 && _writer.Fields is null)
        {
            // the schema of the first feature; the types come from its values
            _writer.Fields = [new("id", null), .. feature.Properties.Select(p => new PipeRecordField($"properties.{p.Key}", null)), new("srs", "integer"),
                new(GisFeatureSets.GeometryField, GisFeatureSets.WkbType)];
        }
        if (feature.Srs is { } srs)
        {
            _srs.Add(srs);
        }
        else
        {
            _withoutSrs = true;
        }
        _writer.Add(feature.ToRecord());
    }

    /// <summary>The set item.</summary>
    public Task<PipeItem> CompleteAsync(CancellationToken cancellationToken = default)
    {
        _writer.Properties["srs"] = _srs.Count == 1 && !_withoutSrs ? _srs.First() : null;
        return _writer.CompleteAsync(cancellationToken);
    }

    public ValueTask DisposeAsync() => _writer.DisposeAsync();
}

/// <summary>The input of a GIS node: items, or record sets read feature by feature.</summary>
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
        await foreach (var feature in GisFeatureSets.ReadAsync(_context, Items, null, cancellationToken))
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

    /// <summary>
    /// The records of all sets with the item of their feature as <see cref="FeaturesAsync"/> makes it, for
    /// <see cref="IPipeRecordSets.GetParameters"/> (<c>$set</c>).
    /// </summary>
    public async IAsyncEnumerable<(PipeRecord Record, PipeItem Item, SpatialNET.IGeometry2D? Geometry)> RecordsAsync(bool geometryInItem = false,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var record in GisFeatureSets.Sets(_context).ReadAsync(_context, Items, cancellationToken))
        {
            var feature = GisFeature.FromRecord(record);
            var geometry = feature.Geometry();
            var item = feature.ToItem(withGeometry: false);
            if (geometryInItem)
            {
                item.Json["geometry"] = GisSpatial.ToJson(geometry);
            }
            yield return (record, item, geometry);
        }
    }

    /// <summary>The features of all sets one after the other.</summary>
    public IAsyncEnumerable<GisFeature> RawFeaturesAsync(IReadOnlyList<string>? orderBy = null, CancellationToken cancellationToken = default)
        => GisFeatureSets.ReadAsync(_context, Items, orderBy, cancellationToken);
}

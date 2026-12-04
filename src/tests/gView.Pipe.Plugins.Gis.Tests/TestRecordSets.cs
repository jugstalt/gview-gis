using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Expressions;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Abstraction.Serialization;
using gView.Pipe.Plugins.Gis.FeatureSets;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>
/// Just enough of the record sets of gView.Pipe (gview-pipe ADR 0049) to run the GIS nodes: Pipe's Core isn't
/// available here. File sets keep their records in memory under the reference of an empty binary; query sets go to
/// the sources of the plugin (<see cref="GisRecordSource"/>) and the summaries of its converter (bbox) are written.
/// </summary>
internal sealed class TestRecordSets : IPipeRecordSets
{
    static public readonly TestRecordSets Instance = new();

    private const string Signature = "test-signature";
    static private readonly HashSet<string> OwnProperties = ["type", "source", "provider", "query", "signature", "count", "fields", "preview"];

    private readonly ConcurrentDictionary<string, List<PipeRecord>> _records = new();
    private readonly Dictionary<string, IPipeRecordBinaryConverter> _converters;
    private readonly Dictionary<string, IPipeRecordSource> _sources;

    public TestRecordSets()
    {
        _converters = new IPipeRecordBinaryConverter[] { new GisWkbConverter() }.ToDictionary(c => c.Type);
        _sources = new IPipeRecordSource[] { new GisRecordSource() }.ToDictionary(s => s.Provider);
    }

    public bool IsSet(PipeItem item) => GisFeatureSets.IsSet(item);

    public bool AreSets(IReadOnlyList<PipeItem> items)
    {
        var sets = items.Count(IsSet);
        if (sets > 0 && sets < items.Count)
        {
            throw new PipeException("The input mixes record sets and items");
        }
        return sets > 0;
    }

    public async IAsyncEnumerable<PipeRecord> ReadAsync(IPipeNodeContext context, IReadOnlyList<PipeItem> sets, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var index = 0L;
        foreach (var set in sets)
        {
            switch (set.Json["source"]?.ToString())
            {
                case "file":
                    foreach (var record in _records[set.Binary[PipeRecordSets.BinaryName].Id])
                    {
                        // written and read again as in the file of Pipe
                        yield return new PipeRecord(JsonNode.Parse(record.Json.ToJsonString())!.AsObject()) { Binary = new(record.Binary), Set = set, Index = index++ };
                    }
                    break;

                case "query":
                    if (set.Json["signature"]?.ToString() != Signature)
                    {
                        throw new PipeException("The record set wasn't made by a node of gView.Pipe");
                    }
                    await foreach (var record in _sources[set.Json["provider"]!.ToString()].ReadAsync(context, set, cancellationToken))
                    {
                        yield return new PipeRecord(record.Json) { Binary = record.Binary, Set = set, Index = index++ };
                    }
                    break;

                default:
                    throw new PipeException("Unknown record set source");
            }
        }
    }

    public async Task<long?> CountAsync(IPipeNodeContext context, IReadOnlyList<PipeItem> sets, CancellationToken cancellationToken = default)
    {
        long total = 0;
        foreach (var set in sets)
        {
            var count = set.Json["source"]?.ToString() == "file"
                ? set.Json["count"]!.GetValue<long>()
                : await _sources[set.Json["provider"]!.ToString()].CountAsync(context, set, cancellationToken);
            if (count is null)
            {
                return null;
            }
            total += count.Value;
        }
        return total;
    }

    public async Task<IPipeRecordSetWriter> CreateAsync(IPipeNodeContext context, IReadOnlyList<PipeItem>? from = null,
        PipeBinaryPlacement placement = PipeBinaryPlacement.Auto, CancellationToken cancellationToken = default)
    {
        var reference = await context.BinaryStore.StoreAsync(new MemoryStream(), "records.prs", "application/x-gview-pipe-records", cancellationToken);
        var writer = new Writer(this, reference);
        if (from is { Count: > 0 })
        {
            writer.Fields = from[0].Json["fields"]?.Deserialize<List<PipeRecordField>>(PipeJson.Options);
            foreach (var (key, value) in from[0].Json)
            {
                if (!OwnProperties.Contains(key) && key != "bbox" && from.All(set => JsonNode.DeepEquals(set.Json[key], value)))
                {
                    writer.Properties[key] = value?.DeepClone();
                }
            }
        }
        return writer;
    }

    public PipeItem CreateQuerySet(string provider, JsonObject query, IEnumerable<PipeRecordField>? fields = null)
        => new(new JsonObject
        {
            ["type"] = PipeRecordSets.Type,
            ["source"] = "query",
            ["provider"] = provider,
            ["query"] = query.DeepClone(),
            ["signature"] = Signature,
            ["fields"] = fields is null ? null : JsonSerializer.SerializeToNode(fields, PipeJson.Options)
        });

    public IPipeRecordSetOutputs CreateOutputs(IPipeNodeContext context, IReadOnlyList<PipeItem> from) => throw new NotSupportedException();
    public PipeItem ItemOf(IPipeNodeContext context, PipeRecord record) => ToItem(record);
    public PipeRecord RecordOf(IPipeNodeContext context, PipeItem item, PipeRecord original) => throw new NotSupportedException();

    /// <summary>The parameters as the fake context binds them: without expressions.</summary>
    public TParameters GetParameters<TParameters>(IPipeNodeContext context, PipeRecord record, PipeItem? item = null) where TParameters : class, new()
        => context.GetParameters<TParameters>(item);

    public PipeExpressionScope CreateExpressionScope(IPipeNodeContext context, PipeRecord record, PipeItem? item = null) => throw new NotSupportedException();

    public PipeItem ToItem(PipeRecord record)
    {
        var json = (JsonObject)record.Json.DeepClone();
        foreach (var (name, binary) in record.Binary)
        {
            json[name] = _converters[binary.Type].ToJson(binary.Data);
        }
        return new PipeItem(json);
    }

    public PipeRecord FromItem(PipeItem item, IReadOnlyDictionary<string, string>? binaryFields = null) => throw new NotSupportedException();

    private sealed class Writer(TestRecordSets sets, PipeBinaryRef reference) : IPipeRecordSetWriter
    {
        private readonly List<PipeRecord> _records = new();
        private readonly Dictionary<string, IPipeRecordBinarySummary?> _summaries = new();

        public long Count => _records.Count;
        public IList<PipeRecordField>? Fields { get; set; }
        public JsonObject Properties { get; } = new();

        public void Add(PipeRecord record)
        {
            _records.Add(record);
            foreach (var binary in record.Binary.Values)
            {
                if (!_summaries.TryGetValue(binary.Type, out var summary))
                {
                    _summaries[binary.Type] = summary = sets._converters.TryGetValue(binary.Type, out var converter) ? converter.CreateSummary() : null;
                }
                summary?.Add(binary.Data);
            }
        }

        public Task<PipeItem> CompleteAsync(CancellationToken cancellationToken = default)
        {
            sets._records[reference.Id] = _records;
            var json = new JsonObject { ["type"] = PipeRecordSets.Type, ["source"] = "file", ["count"] = Count };
            foreach (var (key, value) in Properties)
            {
                json[key] = value?.DeepClone();
            }
            foreach (var summary in _summaries.Values)
            {
                summary?.WriteTo(json);
            }
            if (Fields is not null)
            {
                json["fields"] = JsonSerializer.SerializeToNode(Fields, PipeJson.Options);
            }
            var item = new PipeItem(json);
            item.Binary[PipeRecordSets.BinaryName] = reference;
            return Task.FromResult(item);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>The services the GIS nodes take from the context: the record sets.</summary>
internal sealed class TestServices : IServiceProvider
{
    static public readonly TestServices Instance = new();

    public object? GetService(Type serviceType) => serviceType == typeof(IPipeRecordSets) ? TestRecordSets.Instance : null;
}

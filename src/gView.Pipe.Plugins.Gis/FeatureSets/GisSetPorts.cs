using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Abstraction.Workflows;
using Microsoft.Extensions.Logging;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.FeatureSets;

/// <summary>
/// The output sets of a GIS node with several ports, or with features and plain records: a writer per port and
/// kind, made with the first record that goes there. Records that fail follow the error setting of the node, as
/// <see cref="IPipeRecordSetOutputs.FailAsync"/> of Pipe does.
/// </summary>
internal sealed class GisSetPorts : IAsyncDisposable
{
    private readonly IPipeNodeContext _context;
    private readonly Dictionary<string, GisFeatureSetWriter> _features = new();
    private readonly Dictionary<string, IPipeRecordSetWriter> _records = new();
    private long _failed;

    public GisSetPorts(IPipeNodeContext context)
    {
        _context = context;
    }

    public async ValueTask AddAsync(string port, GisFeature feature, CancellationToken cancellationToken)
    {
        if (!_features.TryGetValue(port, out var writer))
        {
            _features[port] = writer = await GisFeatureSets.CreateAsync(_context, cancellationToken: cancellationToken);
        }
        writer.Add(feature);
    }

    /// <summary>A plain record, e.g. a row with the geometry as WKT for a CSV file.</summary>
    public async ValueTask AddAsync(string port, PipeRecord record, CancellationToken cancellationToken)
    {
        if (!_records.TryGetValue(port, out var writer))
        {
            _records[port] = writer = await GisFeatureSets.Sets(_context).CreateAsync(_context, null, PipeBinaryPlacement.Auto, cancellationToken);
        }
        writer.Add(new PipeRecord(record.Json.Parent is null ? record.Json : (JsonObject)record.Json.DeepClone()) { Binary = record.Binary });
    }

    /// <summary>
    /// A record the node couldn't process: <c>Stop</c> throws, <c>Continue</c> passes it on to <c>main</c> unchanged,
    /// <c>Error output</c> sends it to <c>error</c> with <c>error.message</c>.
    /// </summary>
    public async ValueTask FailAsync(PipeRecord record, Exception error, CancellationToken cancellationToken)
    {
        _failed++;
        switch (_context.ErrorMode)
        {
            case PipeNodeErrorMode.Continue:
                if (_failed <= 10)
                {
                    _context.Logger.LogWarning("Record {Number:N0} passed on unchanged: {Error}", record.Index + 1, error.Message);
                }
                await AddAsync(PipePorts.Main, record, cancellationToken);
                break;

            case PipeNodeErrorMode.ErrorOutput:
                var json = (JsonObject)record.Json.DeepClone();
                json["error"] = new JsonObject { ["message"] = error.Message, ["type"] = error.GetType().Name };
                await AddAsync(PipePorts.Error, record.With(json), cancellationToken);
                break;

            default:
                throw new PipeException($"Record {record.Index + 1:N0}: {error.Message}", error);
        }
    }

    /// <summary>The set items per port; a port with features and plain records gets one set of each.</summary>
    public async Task<PipeNodeResult> CompleteAsync(CancellationToken cancellationToken)
    {
        var outputs = new Dictionary<string, List<PipeItem>>();
        void Add(string port, PipeItem set)
        {
            if (!outputs.TryGetValue(port, out var list))
            {
                outputs[port] = list = new List<PipeItem>();
            }
            list.Add(set);
        }

        foreach (var (port, writer) in _features)
        {
            Add(port, await writer.CompleteAsync(cancellationToken));
        }
        foreach (var (port, writer) in _records)
        {
            Add(port, await writer.CompleteAsync(cancellationToken));
        }
        if (_failed > 0)
        {
            _context.Logger.LogWarning("{Failed:N0} record(s) failed", _failed);
        }
        return new PipeNodeResult(outputs.ToDictionary(p => p.Key, p => (IReadOnlyList<PipeItem>)p.Value));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var writer in _features.Values)
        {
            await writer.DisposeAsync();
        }
        foreach (var writer in _records.Values)
        {
            await writer.DisposeAsync();
        }
    }
}

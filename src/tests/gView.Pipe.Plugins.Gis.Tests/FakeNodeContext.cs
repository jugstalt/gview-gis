using gView.Pipe.Abstraction.Credentials;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Execution;
using gView.Pipe.Abstraction.Expressions;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Abstraction.Serialization;
using gView.Pipe.Abstraction.Variables;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>
/// Just enough of a node context to run a node: parameters are bound as they are (no expressions),
/// credentials come from a dictionary. The Pipe engine isn't available here.
/// </summary>
internal sealed class FakeNodeContext(object parameters, IReadOnlyDictionary<string, IReadOnlyList<JsonObject>> inputs, Dictionary<string, object> credentials) : IPipeNodeContext
{
    public FakeNodeContext(object parameters, IReadOnlyList<JsonObject> input, Dictionary<string, object> credentials)
        : this(parameters, new Dictionary<string, IReadOnlyList<JsonObject>> { [PipePorts.Main] = input }, credentials) { }

    public string WorkflowId => "test";

    /// <summary>The error setting of the node, which nodes on record sets apply per record.</summary>
    public gView.Pipe.Abstraction.Workflows.PipeNodeErrorMode ErrorMode { get; init; } = gView.Pipe.Abstraction.Workflows.PipeNodeErrorMode.Stop;
    public string WorkflowName => "test";
    public string ExecutionId => "test";
    public string NodeId => "node";
    public string NodeName => "node";
    public string Environment => "DEFAULT";
    public PipeResolvedVariables Variables => throw new NotSupportedException();
    public IReadOnlyCollection<string> InputPorts => inputs.Keys.ToList();

    /// <summary>Items with binaries, e.g. feature sets; they win over the JSON inputs of the port.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<PipeItem>> ItemInputs { get; init; } = new Dictionary<string, IReadOnlyList<PipeItem>>();

    public IReadOnlyList<PipeItem> GetInput(string port = PipePorts.Main)
        => ItemInputs.TryGetValue(port, out var items) ? items.Select(i => i.Clone()).ToList()
            : inputs.TryGetValue(port, out var input) ? input.Select(j => new PipeItem((JsonObject)j.DeepClone())).ToList() : [];

    public JsonObject RawParameters { get; } = JsonSerializer.SerializeToNode(parameters, PipeJson.Options)!.AsObject();

    public TParameters GetParameters<TParameters>(PipeItem? item = null, int itemIndex = 0) where TParameters : class, new()
        => RawParameters.Deserialize<TParameters>(PipeJson.Options)!;

    /// <summary>Only a template that is one path, e.g. <c>{{ $json.properties.id }}</c>; the engine isn't here.</summary>
    public JsonNode? Evaluate(string template, PipeItem? item = null, int itemIndex = 0)
    {
        var path = template.Trim();
        if (!path.StartsWith("{{ $json", StringComparison.Ordinal) || !path.EndsWith("}}", StringComparison.Ordinal))
        {
            throw new NotSupportedException(template);
        }
        JsonNode? node = item?.Json;
        foreach (var name in path[8..^2].Trim().Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            node = node?[name];
        }
        return node?.DeepClone();
    }
    public PipeExpressionScope CreateExpressionScope(PipeItem? item = null, int itemIndex = 0) => throw new NotSupportedException();
    public Task<PipeCredential> GetCredentialAsync(string credentialId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<TData> GetCredentialAsync<TData>(string credentialId, CancellationToken cancellationToken = default) where TData : class, new()
        => Task.FromResult((TData)credentials[credentialId]);

    public IPipeBinaryStore BinaryStore { get; init; } = new TestBinaryStore();
    public Task<PipeExecution> ExecuteWorkflowAsync(string workflowId, IReadOnlyList<PipeItem> items, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public ILogger Logger => NullLogger.Instance;

    /// <summary>What the node reported, unthrottled.</summary>
    public List<PipeNodeProgress> Reports { get; } = new();

    public void ReportProgress(PipeNodeProgress progress) => Reports.Add(progress);
    /// <summary>The record sets for the nodes that get sets (<see cref="TestRecordSets"/>).</summary>
    public IServiceProvider Services { get; init; } = TestServices.Instance;

    static public async Task<List<JsonObject>> RunAsync(IPipeNode node, object parameters, Dictionary<string, object> credentials, params JsonObject[] input)
    {
        var result = await node.ExecuteAsync(new FakeNodeContext(parameters, input, credentials), CancellationToken.None);
        return result.Outputs[PipePorts.Main].Select(i => i.Json).ToList();
    }

    /// <summary>All output ports, e.g. the Error output of Write Features.</summary>
    static public async Task<IReadOnlyDictionary<string, List<JsonObject>>> RunPortsAsync(IPipeNode node, object parameters, Dictionary<string, object> credentials, params JsonObject[] input)
    {
        var result = await node.ExecuteAsync(new FakeNodeContext(parameters, input, credentials), CancellationToken.None);
        return result.Outputs.ToDictionary(o => o.Key, o => o.Value.Select(i => i.Json).ToList());
    }

    static public async Task<List<JsonObject>> RunAsync(IPipeNode node, object parameters, IReadOnlyDictionary<string, IReadOnlyList<JsonObject>> inputs)
    {
        var result = await node.ExecuteAsync(new FakeNodeContext(parameters, inputs, new Dictionary<string, object>()), CancellationToken.None);
        return result.Outputs[PipePorts.Main].Select(i => i.Json).ToList();
    }

    /// <summary>Runs a node on items with binaries (feature sets) in <paramref name="store"/>; all output ports.</summary>
    static public async Task<IReadOnlyDictionary<string, IReadOnlyList<PipeItem>>> RunItemsAsync(IPipeNode node, object parameters, Dictionary<string, object> credentials,
        IPipeBinaryStore store, IReadOnlyDictionary<string, IReadOnlyList<PipeItem>> inputs)
    {
        var context = new FakeNodeContext(parameters, new Dictionary<string, IReadOnlyList<JsonObject>>(), credentials) { ItemInputs = inputs, BinaryStore = store };
        var result = await node.ExecuteAsync(context, CancellationToken.None);
        return result.Outputs;
    }

    static public async Task<IReadOnlyList<PipeItem>> RunItemsAsync(IPipeNode node, object parameters, Dictionary<string, object> credentials, IPipeBinaryStore store, params PipeItem[] input)
        => (await RunItemsAsync(node, parameters, credentials, store, new Dictionary<string, IReadOnlyList<PipeItem>> { [PipePorts.Main] = input }))[PipePorts.Main];
}

/// <summary>A binary store in memory; writing piece by piece is the default of the interface.</summary>
internal sealed class TestBinaryStore : IPipeBinaryStore
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _content = new();

    public async Task<PipeBinaryRef> StoreAsync(Stream content, string fileName, string mimeType, CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        var id = Guid.NewGuid().ToString("N");
        _content[id] = buffer.ToArray();
        return new PipeBinaryRef(id, fileName, mimeType, buffer.Length);
    }

    public Task<Stream> OpenReadAsync(PipeBinaryRef reference, CancellationToken cancellationToken = default)
        => Task.FromResult<Stream>(new MemoryStream(_content[reference.Id], writable: false));
}

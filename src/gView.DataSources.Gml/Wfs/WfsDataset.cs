using gView.DataSources.Files;
using gView.Framework.Core.Common;
using gView.Framework.Core.Data;
using gView.Framework.Core.FDB;
using gView.Framework.Core.Geometry;
using gView.Framework.Core.IO;
using gView.Framework.Data;
using gView.Framework.Data.Metadata;
using gView.Framework.Geometry;
using System.Xml;

namespace gView.DataSources.Gml.Wfs;

/// <summary>
/// The feature types of a WFS (ADR 0012): 2.0.0 first, else 1.1.0 or 1.0.0, as the server offers. The features come
/// through the streaming GML reader, page by page where the server pages. Read only.
/// </summary>

public class WfsDatasetBase : DatasetMetadata, IFeatureDataset
{
    private const int MaxParallelSchemas = 8;

    private string _connectionString = "";
    private readonly Dictionary<string, WfsFeatureClass> _classes = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _lock = new(1, 1);
    private ISpatialReference? _spatialReference;

    public WfsConnection Connection { get; private set; } = new("");

    public WfsCapabilities? Capabilities { get; private set; }

    public string ConnectionString => _connectionString;

    public virtual string DatasetGroupName => "OGC/WFS";

    public virtual string DatasetName => "WFS";

    public virtual string ProviderName => "gView WFS Client";

    public DatasetState State { get; private set; } = DatasetState.unknown;

    public string LastErrorMessage { get; set; } = "";

    public string Query_FieldPrefix => "";

    public string Query_FieldPostfix => "";

    public IDatabase Database => null!;

    public Task<bool> SetConnectionString(string connectionString)
    {
        _connectionString = connectionString ?? "";
        Connection = new WfsConnection(_connectionString);
        return Task.FromResult(true);
    }

    public async Task<bool> Open()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(Connection.Url))
            {
                throw new InvalidOperationException("The WFS connection has no url");
            }
            var url = Connection.Version is { } version
                ? WfsConnection.Append(Connection.Url, ("SERVICE", "WFS"), ("REQUEST", "GetCapabilities"), ("VERSION", version))
                : WfsConnection.Append(Connection.Url, ("SERVICE", "WFS"), ("REQUEST", "GetCapabilities"), ("ACCEPTVERSIONS", "2.0.0,1.1.0,1.0.0"));
            Capabilities = WfsCapabilities.Parse(await Connection.GetXmlAsync(url));
            _classes.Clear();
            _spatialReference = Capabilities.FeatureTypes.Select(t => t.Srs).FirstOrDefault(s => s.HasValue) is { } srs
                ? FileSpatialReferences.FromEpsg(srs)
                : null;
            State = DatasetState.opened;
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LastErrorMessage = $"Can't open the WFS {Connection.Url}: {ex.Message}";
            State = DatasetState.unknown;
            return false;
        }
    }

    public async Task<List<IDatasetElement>> Elements()
    {
        var types = Capabilities?.FeatureTypes ?? [];
        using var parallel = new SemaphoreSlim(MaxParallelSchemas);
        var classes = await Task.WhenAll(types.Select(async type =>
        {
            await parallel.WaitAsync();
            try
            {
                return await FeatureClassAsync(type);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LastErrorMessage = $"{type.Name}: {ex.Message}";
                return null;
            }
            finally
            {
                parallel.Release();
            }
        }));
        return classes.OfType<WfsFeatureClass>().Select(c => (IDatasetElement)LayerFactory.Create(c)).ToList();
    }

    public async Task<IDatasetElement> Element(string title)
    {
        var name = title?.Trim() ?? "";
        var types = Capabilities?.FeatureTypes ?? [];
        var type = types.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                   ?? types.FirstOrDefault(t => t.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))
                   ?? types.FirstOrDefault(t => t.Title.Equals(name, StringComparison.OrdinalIgnoreCase));
        return type is null ? null! : LayerFactory.Create(await FeatureClassAsync(type));
    }

    /// <summary>The feature class of a feature type, with its schema; asked for once.</summary>
    public async Task<WfsFeatureClass> FeatureClassAsync(WfsFeatureType type)
    {
        await _lock.WaitAsync();
        try
        {
            if (_classes.TryGetValue(type.Name, out var known))
            {
                return known;
            }
        }
        finally
        {
            _lock.Release();
        }

        var schema = await SchemaAsync(type);
        var featureClass = CreateFeatureClass(type, schema);
        await _lock.WaitAsync();
        try
        {
            return _classes.TryAdd(type.Name, featureClass) ? featureClass : _classes[type.Name];
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>A feature class of a feature type; the WMS dataset of gView makes its own for styles.</summary>
    protected virtual WfsFeatureClass CreateFeatureClass(WfsFeatureType type, WfsSchema schema) => new(this, type, schema);

    /// <summary>
    /// Fields and geometry of a feature type: from DescribeFeatureType, or, where the server can't describe it, guessed
    /// from its first features.
    /// </summary>
    private async Task<WfsSchema> SchemaAsync(WfsFeatureType type)
    {
        var capabilities = Capabilities ?? throw new InvalidOperationException("The WFS is not open");
        var spatialReference = type.Srs is { } srs ? FileSpatialReferences.FromEpsg(srs) : null;
        try
        {
            var url = WfsConnection.Append(capabilities.DescribeFeatureTypeUrl ?? Connection.Url,
                ("SERVICE", "WFS"), ("VERSION", capabilities.VersionText), ("REQUEST", "DescribeFeatureType"),
                (capabilities.Version == WfsClientVersion.V200 ? "TYPENAMES" : "TYPENAME", type.Name));
            var types = GmlSchema.Read(await Connection.GetXmlAsync(url));
            var featureType = types.FirstOrDefault(t => t.Name == type.LocalName && (type.NamespaceUri is null || t.NamespaceUri == type.NamespaceUri))
                              ?? types.FirstOrDefault(t => t.Name == type.LocalName)
                              ?? (types.Count == 1 ? types[0] : null);
            if (featureType is not null)
            {
                var fields = FileValues.BaseFields();
                fields.Add(new Field(GmlFileFormat.IdField, Framework.Core.Data.FieldType.String, 255));
                foreach (var field in featureType.Fields.Where(f => fields.FindField(f.name) is null))
                {
                    fields.Add(field);
                }
                return new WfsSchema(fields, featureType.GeometryType, featureType.GeometryProperty, spatialReference);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or XmlException or GmlServiceException or FormatException)
        {
            // some servers can't describe a type: its first features tell the fields
        }

        var sample = await SampleAsync(type, capabilities);
        var info = sample.Classes.FirstOrDefault();
        return new WfsSchema(info?.Fields ?? FileValues.BaseFields(), info?.GeometryType ?? GeometryType.Unknown, null,
            spatialReference ?? info?.SpatialReference);
    }

    private async Task<FileScan> SampleAsync(WfsFeatureType type, WfsCapabilities capabilities)
    {
        var url = WfsConnection.Append(capabilities.GetFeatureUrl ?? Connection.Url,
            ("SERVICE", "WFS"), ("VERSION", capabilities.VersionText), ("REQUEST", "GetFeature"),
            (capabilities.Version == WfsClientVersion.V200 ? "TYPENAMES" : "TYPENAME", type.Name),
            (capabilities.Version == WfsClientVersion.V200 ? "COUNT" : "MAXFEATURES", "50"));
        await using var stream = await Connection.GetAsync(url);
        return GmlFileFormat.ScanFeatures(GmlFeatureStream.Read(XmlReader.Create(stream, GmlFeatureStream.ReaderSettings)), () => []);
    }

    public Task RefreshClasses()
    {
        _classes.Clear();
        return Task.CompletedTask;
    }

    public Task<IEnvelope> Envelope()
    {
        IEnvelope? envelope = null;
        foreach (var featureClass in _classes.Values.Where(c => c.Envelope is { Width: > 0 } or { Height: > 0 }))
        {
            if (envelope is null)
            {
                envelope = new Envelope(featureClass.Envelope);
            }
            else
            {
                envelope.Union(featureClass.Envelope);
            }
        }
        return Task.FromResult(envelope ?? new Envelope());
    }

    public Task<ISpatialReference> GetSpatialReference() => Task.FromResult(_spatialReference!);

    public void SetSpatialReference(ISpatialReference sRef) => _spatialReference = sRef;

    public Task<bool> LoadAsync(IPersistStream stream) => Task.FromResult(true);

    public void Save(IPersistStream stream) { }

    public void Dispose() { }
}

/// <summary>Fields and geometry of a feature type.</summary>
public sealed record WfsSchema(FieldCollection Fields, GeometryType GeometryType, string? GeometryProperty, ISpatialReference? SpatialReference);

/// <summary>The WFS as dataset of its own; the WMS dataset of gView derives from <see cref="WfsDatasetBase"/>.</summary>
[RegisterPlugIn("5E8A3C9D-7B21-4F64-9D3A-1C2B8E6F4A57")]
public sealed class WfsDataset : WfsDatasetBase
{
}

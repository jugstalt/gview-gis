using gView.Framework.Common;
using gView.Framework.Core.Data;
using gView.Framework.Core.FDB;
using gView.Framework.Core.Geometry;
using gView.Framework.Core.IO;
using gView.Framework.Data;
using gView.Framework.Data.Metadata;
using gView.Framework.Geometry;
using Path = System.IO.Path;

namespace gView.DataSources.Files;

/// <summary>
/// A dataset of files of one format: a file, whose feature classes are those its scan finds, or a folder of such files.
/// In a folder, a file with one feature class gives a class named like the file, one with several <c>&lt;file&gt;_&lt;class&gt;</c>.
/// </summary>
public abstract class FileFeatureDataset : DatasetMetadata, IFeatureDataset
{
    private string _connectionString = "";
    private FileConnection _connection = new("");
    private readonly List<FileFeatureClass> _classes = new();
    private FileFeatureDatabase? _database;
    private ISpatialReference? _spatialReference;

    protected abstract IFileFormat Format { get; }

    /// <summary>The file database that writes new files of the format into the folder of the dataset.</summary>
    protected abstract FileFeatureDatabase CreateDatabase();

    public abstract string DatasetGroupName { get; }

    public abstract string DatasetName { get; }

    public abstract string ProviderName { get; }

    public string ConnectionString => _connectionString;

    public FileConnection Connection => _connection;

    /// <summary>The folder new files go into: the folder of the dataset, or that of its file.</summary>
    public string Folder => File.Exists(_connection.Path) ? Path.GetDirectoryName(Path.GetFullPath(_connection.Path))! : _connection.Path;

    public DatasetState State { get; private set; } = DatasetState.unknown;

    public string LastErrorMessage { get; set; } = "";

    /// <summary>What the scans skipped, e.g. <c>SPLINE: 3, gx:Track: 1</c>; empty if nothing.</summary>
    public string Skipped { get; private set; } = "";

    public string Query_FieldPrefix => "";

    public string Query_FieldPostfix => "";

    public IDatabase Database => DatabaseOf();

    internal FileFeatureDatabase DatabaseOf()
    {
        if (_database is null)
        {
            _database = CreateDatabase();
            _database.Attach(this, Folder);
        }
        return _database;
    }

    public Task<bool> SetConnectionString(string connectionString)
    {
        _connectionString = connectionString ?? "";
        _connection = new FileConnection(_connectionString);
        _database?.Attach(this, Folder);
        return Task.FromResult(true);
    }

    public Task<bool> Open()
    {
        try
        {
            _classes.Clear();
            var skipped = new List<string>();
            var path = _connection.Path;
            var single = File.Exists(path);
            IEnumerable<string> files = single ? [path]
                : Directory.Exists(path) ? Directory.EnumerateFiles(path).Where(f => Format.Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())).Order(StringComparer.OrdinalIgnoreCase)
                : [];

            foreach (var file in files)
            {
                if (_database?.IsWriting(file) == true)
                {
                    continue;
                }
                FileScan scan;
                try
                {
                    scan = FileScanCache.Get(Format, file, _connection);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    throw new InvalidOperationException($"{Path.GetFileName(file)}: {ex.Message}", ex);
                }
                if (scan.SkippedText.Length > 0)
                {
                    skipped.Add(single ? scan.SkippedText : $"{Path.GetFileName(file)}: {scan.SkippedText}");
                }
                foreach (var info in scan.Classes)
                {
                    var name = single ? info.Name
                        : scan.Classes.Count == 1 ? Path.GetFileNameWithoutExtension(file)
                        : $"{Path.GetFileNameWithoutExtension(file)}_{info.Name}";
                    var classInfo = info;
                    var connection = _connection.WithPath(file);
                    _classes.Add(new FileFeatureClass(this, name, info.GeometryType, info.SpatialReference ?? _connection.SpatialReference,
                        info.Fields, info.Envelope, info.Count, () => Format.Read(file, classInfo, connection)));
                }
            }

            Skipped = string.Join("; ", skipped);
            _spatialReference = _classes.Select(c => c.SpatialReference).FirstOrDefault(s => s is not null) ?? _connection.SpatialReference;
            State = DatasetState.opened;
            return Task.FromResult(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LastErrorMessage = ex.Message;
            State = DatasetState.unknown;
            return Task.FromResult(false);
        }
    }

    public Task<List<IDatasetElement>> Elements()
        => Task.FromResult(AllClasses().Select(c => (IDatasetElement)LayerFactory.Create(c)).ToList());

    public Task<IDatasetElement> Element(string title)
        => Task.FromResult(AllClasses().FirstOrDefault(c => c.Name.Equals(title?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } featureClass
            ? (IDatasetElement)LayerFactory.Create(featureClass)
            : null!);

    private IEnumerable<FileFeatureClass> AllClasses()
        => _database is null ? _classes : _classes.Concat(_database.PendingClasses.Where(p => !_classes.Any(c => c.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase))));

    public async Task RefreshClasses() => await Open();

    public Task<IEnvelope> Envelope()
    {
        IEnvelope? envelope = null;
        foreach (var featureClass in _classes.Where(c => c.Envelope is { Width: > 0 } or { Height: > 0 }))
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

    public virtual void Dispose()
    {
        _database?.Dispose();
        _database = null;
    }
}

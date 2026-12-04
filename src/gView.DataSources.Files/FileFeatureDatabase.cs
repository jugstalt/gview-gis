using gView.Framework.Core.Data;
using gView.Framework.Core.Data.Cursors;
using gView.Framework.Core.Data.Filters;
using gView.Framework.Core.FDB;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;

namespace gView.DataSources.Files;

/// <summary>
/// A folder of files of one format that new files are written into (ADR 0012): a created feature class is a new file,
/// filled by Insert and completed by Flush. Files are never changed in place: Update and Delete are refused.
/// </summary>
public abstract class FileFeatureDatabase : IFileFeatureDatabase
{
    private readonly Dictionary<string, (IFileClassWriter Writer, FileFeatureClass Class)> _writers = new(StringComparer.OrdinalIgnoreCase);
    private FileFeatureDataset? _dataset;
    private string _folder = "";

    protected abstract IFileFormat Format { get; }

    /// <summary>A dataset of the format, for <see cref="GetDataset"/>.</summary>
    protected abstract FileFeatureDataset CreateDataset();

    public abstract string DatabaseName { get; }

    public virtual int MaxFieldNameLength => 255;

    public string LastErrorMessage { get; set; } = "";

    public Exception? LastException { get; private set; }

    public int SuggestedInsertFeatureCountPerTransaction => 1000;

    internal void Attach(FileFeatureDataset dataset, string folder)
    {
        _dataset = dataset;
        _folder = folder;
    }

    /// <summary>The classes created here whose files are still being written.</summary>
    internal IEnumerable<FileFeatureClass> PendingClasses => _writers.Values.Select(w => w.Class);

    internal bool IsWriting(string path)
        => _writers.Values.Any(w => Path.GetFullPath(w.Writer.Path).Equals(Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));

    #region IDatabase

    public bool Create(string name)
    {
        try
        {
            Directory.CreateDirectory(name);
            _folder = name;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Fail(ex);
        }
    }

    public Task<bool> Open(string name)
    {
        var connection = new FileConnection(name);
        if (File.Exists(connection.Path))
        {
            _folder = Path.GetDirectoryName(Path.GetFullPath(connection.Path))!;
            return Task.FromResult(true);
        }
        if (Directory.Exists(connection.Path))
        {
            _folder = connection.Path;
            return Task.FromResult(true);
        }
        LastErrorMessage = $"'{connection.Path}' is neither a file nor a folder";
        return Task.FromResult(false);
    }

    #endregion

    #region IFeatureDatabase

    public Task<int> CreateDataset(string name, ISpatialReference sRef) => Task.FromResult(Create(name) ? 0 : -1);

    public Task<int> CreateFeatureClass(string dsname, string fcname, IGeometryDef geomDef, IFieldCollection fields)
    {
        try
        {
            if (geomDef is null || fields is null || string.IsNullOrWhiteSpace(fcname))
            {
                LastErrorMessage = "A feature class needs a name, a geometry and fields";
                return Task.FromResult(-1);
            }
            if (_writers.ContainsKey(fcname) || Format.FilesOf(_folder, fcname).Any(File.Exists))
            {
                LastErrorMessage = $"The feature class '{fcname}' exists already";
                return Task.FromResult(-1);
            }

            Directory.CreateDirectory(_folder);
            var writer = Format.CreateWriter(_folder, fcname, geomDef, fields);
            var classFields = FileValues.BaseFields();
            foreach (var field in FileValues.ValueFields(fields))
            {
                classFields.Add(field);
            }
            var pending = new FileFeatureClass(_dataset ?? throw new InvalidOperationException("The database has no dataset"),
                fcname, geomDef.GeometryType, Format.TargetSpatialReference(geomDef), classFields, null, 0, () => []);
            _writers[fcname] = (writer, pending);
            return Task.FromResult(0);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Task.FromResult(Fail(ex) ? 0 : -1);
        }
    }

    public async Task<IFeatureDataset> GetDataset(string name)
    {
        var dataset = CreateDataset();
        await dataset.SetConnectionString(string.IsNullOrWhiteSpace(name) || name.Equals(DatabaseName, StringComparison.OrdinalIgnoreCase) ? _folder : name);
        await dataset.Open();
        return dataset;
    }

    public Task<bool> DeleteDataset(string dsName)
    {
        LastErrorMessage = "A folder of files is not deleted here";
        return Task.FromResult(false);
    }

    public Task<bool> DeleteFeatureClass(string fcName)
    {
        try
        {
            if (_writers.Remove(fcName, out var pending))
            {
                pending.Writer.Dispose();
            }
            foreach (var file in Format.FilesOf(_folder, fcName).Where(File.Exists))
            {
                File.Delete(file);
            }
            return Task.FromResult(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Task.FromResult(Fail(ex));
        }
    }

    public Task<bool> RenameDataset(string name, string newName) => Refuse("renamed");

    public Task<bool> RenameFeatureClass(string name, string newName) => Refuse("renamed");

    public Task<IFeatureCursor> Query(IFeatureClass fc, IQueryFilter filter) => fc.GetFeatures(filter);

    public Task<string[]> DatasetNames() => Task.FromResult(new[] { _folder });

    #endregion

    #region IFeatureUpdater

    public Task<bool> Insert(IFeatureClass fClass, IFeature feature) => Insert(fClass, [feature]);

    public Task<bool> Insert(IFeatureClass fClass, List<IFeature> features, bool returnIds = false)
    {
        if (fClass is null || !_writers.TryGetValue(fClass.Name, out var pending))
        {
            LastErrorMessage = $"{DatabaseName} writes only new files: '{fClass?.Name}' was not created here";
            return Task.FromResult(false);
        }
        try
        {
            foreach (var feature in features.Where(f => f is not null))
            {
                pending.Writer.Write(feature);
            }
            return Task.FromResult(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Task.FromResult(Fail(ex));
        }
    }

    public Task<bool> Update(IFeatureClass fClass, IFeature feature) => Refuse("updated");

    public Task<bool> Update(IFeatureClass fClass, List<IFeature> features) => Refuse("updated");

    public Task<bool> Delete(IFeatureClass fClass, int oid) => Refuse("deleted from");

    public Task<bool> Delete(IFeatureClass fClass, string where) => Refuse("deleted from");

    #endregion

    /// <summary>Completes the file of a feature class created here; afterwards the dataset reads it like any other.</summary>
    public bool Flush(IFeatureClass fc)
    {
        if (fc is null || !_writers.Remove(fc.Name, out var pending))
        {
            return true;   // nothing pending: written already, or not written here
        }
        try
        {
            pending.Writer.Close();
            pending.Writer.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Fail(ex);
        }
    }

    public void Dispose()
    {
        foreach (var (writer, _) in _writers.Values)
        {
            try
            {
                writer.Close();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LastException = ex;
            }
            writer.Dispose();
        }
        _writers.Clear();
    }

    private Task<bool> Refuse(string what)
    {
        LastErrorMessage = $"{DatabaseName} files are written new and never {what}: insert into a new file, or write to a database";
        return Task.FromResult(false);
    }

    private bool Fail(Exception ex)
    {
        LastException = ex;
        LastErrorMessage = ex.Message;
        return false;
    }
}

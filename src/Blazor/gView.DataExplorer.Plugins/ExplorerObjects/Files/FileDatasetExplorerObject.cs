using gView.DataExplorer.Plugins.ExplorerObjects.Base;
using gView.DataExplorer.Plugins.ExplorerObjects.Extensions;
using gView.DataSources.Files;
using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.DataExplorer.Abstraction;
using gView.Framework.DataExplorer.Events;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace gView.DataExplorer.Plugins.ExplorerObjects.Files;

/// <summary>
/// A GML, KML or DXF file in the explorer (gView ADR 0012): its feature classes are the children, e.g. the
/// feature types of a GML or <c>points</c>, <c>lines</c> and <c>polygons</c> of a KML.
/// </summary>
public abstract class FileDatasetExplorerObject : ExplorerParentObject<IExplorerObject>,
                                                  IExplorerFileObject,
                                                  IExplorerObjectCustomContentValues,
                                                  ISerializableExplorerObject,
                                                  IExplorerObjectDeletable
{
    private string _filename = "";

    protected FileDatasetExplorerObject() : base() { }

    protected FileDatasetExplorerObject(IExplorerObject parent, string filename)
        : base(parent, 2)
    {
        _filename = filename;
    }

    /// <summary>A new object of the same kind for a file.</summary>
    protected abstract FileDatasetExplorerObject Create(IExplorerObject parent, string filename);

    /// <summary>A new dataset of the format.</summary>
    protected abstract FileFeatureDataset CreateDataset();

    /// <summary>The files that belong to the file, e.g. the schema of a GML; deleted with it.</summary>
    protected virtual IEnumerable<string> CompanionFiles(string filename) => [];

    public abstract string Filter { get; }

    public abstract string Type { get; }

    public abstract string Icon { get; }

    public string Name => Path.GetFileName(_filename);

    public string FullName => _filename;

    public Task<IExplorerFileObject?> CreateInstance(IExplorerObject parent, string filename)
        => Task.FromResult<IExplorerFileObject?>(File.Exists(filename) ? Create(parent, filename) : null);

    public Task<object?> GetInstanceAsync() => Task.FromResult<object?>(null);

    async public Task<IExplorerObject?> CreateInstanceByFullName(string fullName, ISerializableExplorerObjectCache? cache)
    {
        var obj = cache?.Contains(fullName) == true ? cache[fullName] : await CreateInstance(new NullParentExplorerObject(), fullName);
        if (obj != null)
        {
            cache?.Append(obj);
        }
        return obj;
    }

    async public override Task<bool> Refresh()
    {
        await base.Refresh();
        using var dataset = CreateDataset();
        await dataset.SetConnectionString(_filename);
        if (!await dataset.Open())
        {
            throw new Exception(dataset.LastErrorMessage);
        }
        foreach (var element in await dataset.Elements())
        {
            if (element?.Class is IFeatureClass)
            {
                AddChildObject(new FileFeatureClassExplorerObject(this, _filename, element));
            }
        }
        return true;
    }

    public event ExplorerObjectDeletedEvent? ExplorerObjectDeleted;

    public Task<bool> DeleteExplorerObject(ExplorerObjectEventArgs e)
    {
        foreach (var file in CompanionFiles(_filename).Where(File.Exists))
        {
            File.Delete(file);
        }
        File.Delete(_filename);
        ExplorerObjectDeleted?.Invoke(this);
        return Task.FromResult(true);
    }

    public IDictionary<string, object?> GetCustomContentValues() => _filename.GetFileProperties();
}

/// <summary>A feature class of a GML, KML or DXF file.</summary>
public class FileFeatureClassExplorerObject : ExplorerObjectCls<FileDatasetExplorerObject, IFeatureClass>,
                                              IExplorerSimpleObject,
                                              ISerializableExplorerObject
{
    private readonly string _filename = "", _name = "", _type = "Feature class", _icon = "basic:code-markup";
    private IFeatureClass? _featureClass;

    public FileFeatureClassExplorerObject() : base() { }

    public FileFeatureClassExplorerObject(FileDatasetExplorerObject parent, string filename, IDatasetElement element)
        : base(parent, 1)
    {
        _filename = filename;
        _name = element.Title;
        _featureClass = element.Class as IFeatureClass;
        (_icon, _type) = _featureClass?.GeometryType switch
        {
            GeometryType.Point or GeometryType.Multipoint => ("basic:dot-filled", "Point Featureclass"),
            GeometryType.Polyline => ("webgis:shape-polyline", "Polyline Featureclass"),
            GeometryType.Polygon or GeometryType.Envelope => ("webgis:shape-polygon", "Polygon Featureclass"),
            _ => (_icon, _type)
        };
    }

    public string Name => _name;

    public string FullName => _filename + (_filename != "" ? @"\" : "") + _name;

    public string Type => _type;

    public string Icon => _icon;

    public void Dispose() => _featureClass = null;

    public Task<object?> GetInstanceAsync() => Task.FromResult<object?>(_featureClass);

    public Task<IExplorerObject?> CreateInstanceByFullName(string fullName, ISerializableExplorerObjectCache? cache)
        => Task.FromResult<IExplorerObject?>(null);
}

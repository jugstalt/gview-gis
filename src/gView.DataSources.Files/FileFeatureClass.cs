using gView.Framework.Core.Data;
using gView.Framework.Core.Data.Cursors;
using gView.Framework.Core.Data.Filters;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using gView.Framework.Data.Filters;
using gView.Framework.Geometry;

namespace gView.DataSources.Files;

/// <summary>
/// A feature class of a file: the schema and numbers of its scan, and the features read from the file again for every
/// query. The object ids are the numbers of the features in the file, from 1.
/// </summary>
public class FileFeatureClass : IFeatureClass
{
    private readonly Func<IEnumerable<IFeature>> _read;
    private readonly int _count;

    public FileFeatureClass(IDataset dataset, string name, GeometryType geometryType, ISpatialReference? spatialReference,
        IFieldCollection fields, IEnvelope? envelope, int count, Func<IEnumerable<IFeature>> read)
    {
        Dataset = dataset;
        Name = name;
        GeometryType = geometryType;
        SpatialReference = spatialReference;
        Fields = fields;
        Envelope = envelope ?? new Envelope();
        _count = count;
        _read = read;
    }

    public string Name { get; }

    public string Aliasname => Name;

    public virtual IDataset Dataset { get; }

    public string ShapeFieldName => FileValues.ShapeField;

    public string IDFieldName => FileValues.IdField;

    public IEnvelope Envelope { get; }

    public IFieldCollection Fields { get; }

    public bool HasZ => false;

    public bool HasM => false;

    public ISpatialReference? SpatialReference { get; }

    public GeometryType GeometryType { get; }

    public GeometryFieldType GeometryFieldType => GeometryFieldType.Default;

    public IField FindField(string name) => Fields.FindField(name);

    public virtual Task<int> CountFeatures() => Task.FromResult(_count);

    /// <summary>
    /// The features for a query, as the source gives them; the cursor applies the filter afterwards. A file gives all,
    /// a service may filter already.
    /// </summary>
    protected virtual IEnumerable<IFeature> Read(IQueryFilter? filter) => _read();

    /// <summary>The features with their object id, as the file gives them, without any filter.</summary>
    public IEnumerable<IFeature> ReadAll() => ReadAll(null);

    private IEnumerable<IFeature> ReadAll(IQueryFilter? filter)
    {
        var oid = 0;
        foreach (var feature in Read(filter))
        {
            oid++;
            if (feature is Feature f)
            {
                f.OID = oid;
            }
            if (feature.FindField(FileValues.IdField) is null)
            {
                feature.Fields.Insert(0, new FieldValue(FileValues.IdField, oid));
            }
            yield return feature;
        }
    }

    public Task<IFeatureCursor> GetFeatures(IQueryFilter filter)
    {
        if (filter is ISpatialFilter spatialFilter && SpatialReference is not null && spatialFilter.FilterSpatialReference is not null
            && !spatialFilter.FilterSpatialReference.Equals(SpatialReference))
        {
            var clone = (ISpatialFilter)spatialFilter.Clone();
            clone.Geometry = GeometricTransformerFactory.Transform2D(spatialFilter.Geometry, spatialFilter.FilterSpatialReference, SpatialReference,
                spatialFilter.DatumTransformations);
            clone.FilterSpatialReference = SpatialReference;
            filter = clone;
        }

        return Task.FromResult<IFeatureCursor>(filter is DistinctFilter distinct
            ? new FileDistinctCursor(ReadAll(filter), distinct)
            : new FileFeatureCursor(this, ReadAll(filter), filter));
    }

    public async Task<ICursor> Search(IQueryFilter filter) => await GetFeatures(filter);

    public Task<ISelectionSet> Select(IQueryFilter filter) => Task.FromResult<ISelectionSet>(null!);
}

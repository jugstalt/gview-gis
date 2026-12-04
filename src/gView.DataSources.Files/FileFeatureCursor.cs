using gView.Framework.Core.Data;
using gView.Framework.Core.Data.Cursors;
using gView.Framework.Core.Data.Filters;
using gView.Framework.Data;
using gView.Framework.Data.Filters;
using gView.Framework.Geometry;

namespace gView.DataSources.Files;

/// <summary>
/// The features of a file one by one, filtered by object ids, the envelope and geometry of a spatial filter, and the
/// where clause; projected into the srs the filter asks for.
/// </summary>
internal sealed class FileFeatureCursor : FeatureCursor
{
    private readonly IEnumerator<IFeature> _features;
    private readonly ISpatialFilter? _spatialFilter;
    private readonly HashSet<int>? _ids;
    private readonly FileWhere? _where;

    public FileFeatureCursor(FileFeatureClass featureClass, IEnumerable<IFeature> features, IQueryFilter? filter)
        : base(featureClass, featureClass.SpatialReference, filter?.FeatureSpatialReference, filter?.DatumTransformations)
    {
        _features = features.GetEnumerator();
        _spatialFilter = filter as ISpatialFilter;
        _ids = filter is IRowIDFilter rowIds && rowIds.IDs is { } ids ? ids.ToHashSet() : null;
        _where = FileWhere.Parse(filter?.WhereClause);
    }

    public override Task<IFeature> NextFeature()
    {
        while (_features.MoveNext())
        {
            var feature = _features.Current;
            if (_ids is not null && !_ids.Contains(feature.OID))
            {
                continue;
            }
            if (_spatialFilter?.Geometry is not null
                && (feature.Shape is null || !_spatialFilter.Geometry.Envelope.Intersects(feature.Shape.Envelope)
                    || !SpatialRelation.Check(_spatialFilter, feature.Shape)))
            {
                continue;
            }
            if (_where is not null && !_where.Matches(feature))
            {
                continue;
            }

            Transform(feature);
            return Task.FromResult(feature);
        }
        return Task.FromResult<IFeature>(null!);
    }

    public override void Dispose() => _features.Dispose();
}

/// <summary>The distinct values of one field, e.g. for the values of a field in a filter dialog.</summary>
internal sealed class FileDistinctCursor : IFeatureCursor
{
    private readonly string _field;
    private readonly IEnumerator<object> _values;

    public FileDistinctCursor(IEnumerable<IFeature> features, DistinctFilter filter)
    {
        _field = filter.SubFields?.Trim().Replace(",", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var where = FileWhere.Parse(filter.WhereClause);
        var seen = new HashSet<object>();
        var values = new List<object>();
        foreach (var feature in features)
        {
            if (where is not null && !where.Matches(feature))
            {
                continue;
            }
            if (feature[_field] is { } value && value is not DBNull && seen.Add(value))
            {
                values.Add(value);
            }
        }
        _values = values.GetEnumerator();
    }

    public Task<IFeature> NextFeature()
    {
        if (!_values.MoveNext())
        {
            return Task.FromResult<IFeature>(null!);
        }
        var feature = new Feature();
        feature.Fields.Add(new FieldValue(_field, _values.Current));
        return Task.FromResult<IFeature>(feature);
    }

    public void Dispose() => _values.Dispose();
}

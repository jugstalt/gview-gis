#nullable enable

using gView.Framework.Core.Data;
using gView.Framework.Core.Data.Cursors;
using gView.Framework.Core.Data.Filters;
using gView.Framework.Core.Geometry;
using gView.GeoJsonService.DTOs;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace gView.Server.EndPoints.GeoJsonService.Extensions;

internal static class FeatureLayerExtensions
{
    /// <summary>
    /// The features of the layer for identify/find: the filter reads one feature more than <paramref name="limit"/>
    /// (exceededLimit). Null if no feature matches.
    /// </summary>
    public static async Task<IdentifyResult?> IdentifyResultAsync(this IFeatureLayer layer, string layerName,
        IQueryFilter filter, int limit, ISpatialReference? outSRef, GeometryResult returnGeometry, GeometryOptions geometryOptions)
    {
        var featureClass = layer.FeatureClass;
        var features = new List<gView.GeoJsonService.DTOs.Feature>();
        using (var cursor = await featureClass.Search(filter) as IFeatureCursor)
        {
            IFeature feature;
            while (cursor is not null && (feature = await cursor.NextFeature()) is not null)
            {
                features.Add(feature.ToGeoJsonFeature(featureClass.IDFieldName, returnGeometry, geometryOptions));
            }
        }

        if (features.Count == 0)
        {
            return null;
        }

        bool exceededLimit = features.Count > limit;
        return new IdentifyResult()
        {
            LayerId = layer.ID.ToString(),
            LayerName = layerName,
            FeatureCollection = new FeatureCollection()
            {
                CRS = outSRef is not null ? CoordinateReferenceSystem.CreateByName(outSRef.Name) : null,
                Features = exceededLimit ? features.Take(limit).ToList() : features,
                ExceededLimit = exceededLimit
            }
        };
    }
}

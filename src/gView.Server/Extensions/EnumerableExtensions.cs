#nullable enable

using gView.Framework.Core.Geometry;
using gView.Framework.Geometry;
using gView.Server.Models;
using System.Collections.Generic;

namespace gView.Server.Extensions;

internal static class EnumerableExtensions
{
    /// <summary>Test map projections of EPSG codes, unknown codes are left out</summary>
    public static IDictionary<string, TestMapProjection> TestMapProjections(this IEnumerable<int> epsgCodes)
    {
        var result = new Dictionary<string, TestMapProjection>();

        foreach (var code in epsgCodes)
        {
            ISpatialReference? sRef = null;
            try
            {
                sRef = SpatialReference.FromID($"epsg:{code}");
            }
            catch { }

            var projection = sRef.ToTestMapProjection();
            if (projection is not null)
            {
                result[$"EPSG:{code}"] = projection;
            }
        }

        return result;
    }
}

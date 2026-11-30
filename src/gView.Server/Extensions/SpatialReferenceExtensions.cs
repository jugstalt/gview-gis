#nullable enable

using gView.Framework.Core.Geometry;
using gView.Framework.Geometry;
using gView.Server.Models;
using System;

namespace gView.Server.Extensions;

internal static class SpatialReferenceExtensions
{
    /// <summary>
    /// The projection for OpenLayers: the proj4 definition and the axis orientation as WMS 1.3.0
    /// expects it ("neu": north first, like the GML3 axis order of gView)
    /// </summary>
    public static TestMapProjection? ToTestMapProjection(this ISpatialReference? sRef)
    {
        if (sRef is null)
        {
            return null;
        }

        var proj4 = SpatialReference.ToProj4(sRef);
        if (String.IsNullOrWhiteSpace(proj4))
        {
            return null;
        }

        return new TestMapProjection(
            proj4,
            sRef.Gml3AxisX == AxisDirection.North ? "neu" : "enu");
    }
}

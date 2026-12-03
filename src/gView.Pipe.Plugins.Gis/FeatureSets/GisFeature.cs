using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.OGC;
using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using SpatialNET;
using SpatialNET.IO;
using System.Text.Json.Nodes;
using G = gView.Framework.Geometry;

namespace gView.Pipe.Plugins.Gis.FeatureSets;

/// <summary>
/// One feature of a feature set (gView ADR 0006): object id, properties, srs and the geometry as 2D WKB.
/// WKB is what both gView (Write Features) and SpatialNET (the spatial nodes) read without going through GeoJSON.
/// </summary>
internal sealed class GisFeature
{
    public JsonNode? Id { get; init; }
    public JsonObject Properties { get; init; } = new();
    public int? Srs { get; init; }
    public byte[]? Wkb { get; init; }

    #region from

    static public GisFeature FromGView(IFeature feature, IFeatureClass featureClass, int? srs)
        => new()
        {
            Id = feature.OID,
            Properties = GisGeoJson.Properties(feature, featureClass),
            Srs = srs,
            Wkb = ToWkb(feature.Shape)
        };

    /// <summary>A feature of an item; <paramref name="geometry"/> replaces that of the item when given.</summary>
    static public GisFeature FromItem(PipeItem item, IGeometry2D? geometry, bool useGeometry)
    {
        var json = item.Json;
        return new()
        {
            Id = json["id"]?.DeepClone(),
            Properties = json["properties"] is JsonObject properties ? (JsonObject)properties.DeepClone() : new JsonObject(),
            Srs = GisSpatialReferences.ToEpsg(json["srs"]),
            Wkb = ToWkb(useGeometry ? geometry : GisSpatial.Geometry(item))
        };
    }

    static public byte[]? ToWkb(IGeometry2D? geometry)
        => GisSpatial.IsEmpty(geometry) ? null : SpatialNET.IO.Wkb.ToWkb(geometry!, WkbOptions.Default);

    static public byte[]? ToWkb(IGeometry? geometry)
    {
        if (geometry is IEnvelope envelope)
        {
            geometry = new G.Polygon(new G.Ring(new List<IPoint>
            {
                new G.Point(envelope.MinX, envelope.MinY), new G.Point(envelope.MaxX, envelope.MinY),
                new G.Point(envelope.MaxX, envelope.MaxY), new G.Point(envelope.MinX, envelope.MaxY)
            }));
        }
        return geometry switch
        {
            null => null,
            IPolygon { RingCount: 0 } or IPolyline { PathCount: 0 } => null,
            IMultiPoint { PointCount: 0 } => null,
            _ => OGC.GeometryToWKB(geometry, 0, OGC.WkbByteOrder.Ndr)
        };
    }

    #endregion

    #region to

    /// <summary>The geometry for the spatial nodes, or null.</summary>
    public IGeometry2D? Geometry()
    {
        if (Wkb is null)
        {
            return null;
        }
        try
        {
            var geometry = SpatialNET.IO.Wkb.Read(Wkb, GisSpatial.Factory);
            return GisSpatial.IsEmpty(geometry) ? null : geometry;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or ArgumentException)
        {
            throw new PipeException($"Invalid geometry of feature {Id?.ToJsonString()}: {ex.Message}");
        }
    }

    /// <summary>The geometry for gView (Write Features), or null.</summary>
    public IGeometry? GViewGeometry() => Wkb is null ? null : OGC.WKBToGeometry(Wkb);

    /// <summary>
    /// The feature as item <c>{ type, id, geometry, properties, srs }</c>. Without <paramref name="withGeometry"/> the
    /// geometry is null, e.g. for a node that gets it from <see cref="Geometry"/> and only needs the item for its
    /// properties and expressions. The item owns its properties.
    /// </summary>
    public PipeItem ToItem(bool withGeometry)
        => new(new JsonObject
        {
            ["type"] = "Feature",
            ["id"] = Id?.DeepClone(),
            ["geometry"] = withGeometry ? GisSpatial.ToJson(Geometry()) : null,
            ["properties"] = Properties.DeepClone(),
            ["srs"] = Srs
        });

    #endregion
}

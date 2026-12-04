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
/// One feature of a record set (gview-pipe ADR 0049): object id, properties, srs and the geometry as 2D WKB.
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

    /// <summary>
    /// A feature of a record: a GIS record <c>{ type: "Feature", id, properties, srs }</c>, or a flat record of another
    /// source (e.g. a row of the SQL node) whose fields become the properties. The geometry is the binary field
    /// <c>geometry</c>, or else the first of type <c>wkb</c>; the srs that of the record, or else that of its set.
    /// </summary>
    static public GisFeature FromRecord(PipeRecord record)
    {
        var json = record.Json;
        var isFeature = json["properties"] is JsonObject;
        var wkb = record.Binary.TryGetValue(GisFeatureSets.GeometryField, out var geometry) && geometry.Type == GisFeatureSets.WkbType
            ? geometry
            : record.Binary.Values.FirstOrDefault(b => b.Type == GisFeatureSets.WkbType);
        return new()
        {
            Id = isFeature ? json["id"] : null,
            Properties = isFeature ? (JsonObject)json["properties"]! : json,
            Srs = GisSpatialReferences.ToEpsg(isFeature ? json["srs"] : null) ?? GisSpatialReferences.ToEpsg(record.Set?.Json["srs"]),
            Wkb = wkb?.Data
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
            // gView writes the points of a multipoint without their own header, which WKB readers (its own too) expect
            IMultiPoint points => ToWkb(GisSpatial.Factory.CreateMultiPoint(
                Enumerable.Range(0, points.PointCount).Select(i => new SpatialNET.Coordinate(points[i].X, points[i].Y)).ToArray(), null)),
            _ =>OGC.GeometryToWKB(geometry, 0, OGC.WkbByteOrder.Ndr)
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

    /// <summary>
    /// The feature as record <c>{ type: "Feature", id, properties, srs }</c> with the geometry as binary field
    /// <c>geometry</c> of type <c>wkb</c>: <i>To items</i> of the Record Set node gives the items of <see cref="ToItem"/>.
    /// </summary>
    public PipeRecord ToRecord()
    {
        var record = new PipeRecord(new JsonObject
        {
            ["type"] = "Feature",
            ["id"] = Id?.DeepClone(),
            ["properties"] = Properties.Parent is null ? Properties : Properties.DeepClone(),
            ["srs"] = Srs
        });
        if (Wkb is not null)
        {
            record.Binary[GisFeatureSets.GeometryField] = new PipeRecordBinary(GisFeatureSets.WkbType, Wkb);
        }
        return record;
    }

    #endregion
}

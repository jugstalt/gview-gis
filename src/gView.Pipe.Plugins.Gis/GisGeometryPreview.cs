using gView.Framework.Core.Geometry;
using gView.Framework.Geometry;
using gView.Pipe.Abstraction.Data;
using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

/// <summary>
/// Projects geometries to EPSG:4326 for the map of the data inspector (gview-pipe ADR 0052), with the projections
/// of gView, the same ones Read Features and Reproject use. One transformer per call, i.e. per srs of the items.
/// </summary>
public sealed class GisGeometryPreview : IPipeGeometryPreview
{
    private const int Wgs84 = 4326;

    private readonly ConcurrentDictionary<int, bool> _known = new();

    public bool CanProject(int srs)
        => srs > 0 && _known.GetOrAdd(srs, static code =>
        {
            try
            {
                // gView gives an empty definition for a code it doesn't know
                return SpatialReference.FromID($"epsg:{code}")?.Parameters?.Any(p => !string.IsNullOrWhiteSpace(p)) == true;
            }
            catch (Exception)  // an unknown or broken definition only means: not drawn
            {
                return false;
            }
        });

    public IReadOnlyList<JsonObject?> ToWgs84(IReadOnlyList<JsonObject> geometries, int srs)
    {
        var result = new JsonObject?[geometries.Count];
        if (geometries.Count == 0 || !CanProject(srs))
        {
            return result;
        }

        using var transformer = GeometricTransformerFactory.Create(null);
        transformer.SetSpatialReferences(GisSpatialReferences.FromEpsg(srs), GisSpatialReferences.FromEpsg(Wgs84));

        for (var i = 0; i < geometries.Count; i++)
        {
            try
            {
                if (GisGeoJson.ToGeometry(geometries[i]) is { } geometry
                    && transformer.Transform2D(geometry) is IGeometry projected)
                {
                    result[i] = GisGeoJson.ToGeoJson(projected);
                }
            }
            catch (Exception)  // one broken geometry stays null, the others are drawn
            {
                result[i] = null;
            }
        }
        return result;
    }
}

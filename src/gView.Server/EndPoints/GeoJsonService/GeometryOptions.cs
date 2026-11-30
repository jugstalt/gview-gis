#nullable enable

namespace gView.Server.EndPoints.GeoJsonService;

/// <summary>How the geometries of a result are written (query, identify, find)</summary>
/// <param name="MaxAllowableOffset">generalize lines and polygons: vertices closer than this (in output units) are dropped</param>
/// <param name="Precision">round the coordinates to this number of decimal places</param>
internal sealed record GeometryOptions(double? MaxAllowableOffset = null, int? Precision = null)
{
    public static readonly GeometryOptions None = new();
}

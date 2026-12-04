using SpatialNET;

namespace gView.Pipe.Plugins.Gis;

/// <summary>The vertices of a geometry with the number of their part (from 1): ring, path or point.</summary>
static internal class GisVertices
{
    public readonly record struct Vertex(Coordinate Coordinate, int Part);

    /// <summary>The vertices in order; the closing point of a ring, which repeats its first, is left out.</summary>
    static public IEnumerable<Vertex> Of(IGeometry2D geometry)
    {
        switch (geometry)
        {
            case IPoint2D point:
                yield return new Vertex(new Coordinate(point.X, point.Y), 1);
                break;

            case IMultiPoint2D points:
                for (var i = 0; i < points.PointCount; i++)
                {
                    yield return new Vertex(new Coordinate(points[i].X, points[i].Y), i + 1);
                }
                break;

            case IPolyline2D polyline:
                for (var p = 0; p < polyline.PathCount; p++)
                {
                    var path = polyline[p];
                    for (var i = 0; i < path.PointCount; i++)
                    {
                        yield return new Vertex(new Coordinate(path[i].X, path[i].Y), p + 1);
                    }
                }
                break;

            case IPolygon2D polygon:
                for (var r = 0; r < polygon.RingCount; r++)
                {
                    var ring = polygon[r];
                    var count = ring.PointCount;
                    if (count > 1 && ring[0].X == ring[count - 1].X && ring[0].Y == ring[count - 1].Y)
                    {
                        count--;
                    }
                    for (var i = 0; i < count; i++)
                    {
                        yield return new Vertex(new Coordinate(ring[i].X, ring[i].Y), r + 1);
                    }
                }
                break;
        }
    }
}

using SpatialNET;

namespace gView.Pipe.Plugins.Gis;

/// <summary>
/// The overlay of all areas (ADR 0014): the rings of all polygons go into one <c>Polygonize</c>, which nodes them on one
/// grid and returns every bounded face; a point inside each face finds the polygons that cover it. Used by Overlay of
/// Spatial Aggregate and by the rules Overlaps and Gaps of Check Topology.
/// </summary>
static internal class GisOverlay
{
    /// <summary>
    /// A piece of the plane. <paramref name="Sources"/>: the positions of the polygons that cover it, ascending; for a
    /// gap the polygons that border it.
    /// </summary>
    public sealed record Piece(IPolygon2D Geometry, IReadOnlyList<int> Sources, bool Gap)
    {
        public int Overlaps => Gap ? 0 : Sources.Count;
    }

    /// <param name="polygons">The polygons by position; null for features that are no polygon.</param>
    /// <param name="gaps">Whether enclosed areas that no polygon covers come out too.</param>
    static public List<Piece> Overlay(IReadOnlyList<IPolygon2D?> polygons, bool gaps, double? gridSize, IGeometryFactory factory,
        CancellationToken cancellationToken)
    {
        var paths = new List<ReadOnlyMemory<Coordinate>>();
        foreach (var polygon in polygons)
        {
            if (polygon is null)
            {
                continue;
            }
            for (var r = 0; r < polygon.RingCount; r++)
            {
                var ring = polygon[r];
                if (ring.PointCount < 3)
                {
                    continue;
                }
                var coordinates = new List<Coordinate>(ring.PointCount + 1);
                for (var i = 0; i < ring.PointCount; i++)
                {
                    coordinates.Add(new Coordinate(ring[i].X, ring[i].Y));
                }
                if (coordinates[0].X != coordinates[^1].X || coordinates[0].Y != coordinates[^1].Y)
                {
                    coordinates.Add(coordinates[0]);
                }
                paths.Add(coordinates.ToArray());
            }
        }
        if (paths.Count == 0)
        {
            return [];
        }

        cancellationToken.ThrowIfCancellationRequested();
        var faces = factory.CreatePolyline(paths.ToArray(), null).Polygonize(factory, gridSize);
        var index = polygons.Select((p, i) => (Index: i, Polygon: p)).Where(p => p.Polygon is not null).ToSpatialIndex(p => p.Polygon!.Envelope());

        var pieces = new List<Piece>(faces.Count);
        foreach (var face in faces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (face.PointOnSurface() is not { } inside)
            {
                continue;
            }
            var sources = index.Query(new Envelope2D(inside.X, inside.Y, inside.X, inside.Y))
                .Where(p => p.Polygon!.Locate(inside) == Location.Inside)
                .Select(p => p.Index)
                .Order()
                .ToList();
            if (sources.Count > 0)
            {
                pieces.Add(new Piece(face, sources, false));
            }
            else if (gaps)
            {
                var borders = index.Query(face.Envelope())
                    .Where(p => p.Polygon!.Intersects(face))
                    .Select(p => p.Index)
                    .Order()
                    .ToList();
                pieces.Add(new Piece(face, borders, true));
            }
        }
        return pieces;
    }
}

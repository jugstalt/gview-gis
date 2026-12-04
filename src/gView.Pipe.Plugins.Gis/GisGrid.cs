using gView.Pipe.Abstraction;
using SpatialNET;
using System.Globalization;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

/// <summary>
/// Cells over the bounding box of a geometry. Rows and columns are counted from the origin of the srs, so the
/// cells of neighbouring items fit together and have the same row and col where they meet.
/// </summary>
static internal class GisGrid
{
    public readonly record struct Cell(long Row, long Col, IGeometry2D Geometry);

    static public IEnumerable<Cell> Cells(IGeometry2D geometry, double size, GisGridShape shape, bool onlyIntersecting, int maxCells)
    {
        if (!(size > 0) || !double.IsFinite(size))
        {
            throw new PipeException("Cell size must be greater than 0");
        }
        var e = geometry.Envelope();
        if (e.IsEmpty)
        {
            return [];
        }

        // hexagons with pointed tops: width = size, radius = size / √3, rows 1.5 radius apart, every other row shifted half a cell
        var radius = size / Math.Sqrt(3);
        var (rowHeight, margin) = shape == GisGridShape.Hexagon ? (1.5 * radius, 1) : (size, 0);
        var firstCol = (long)Math.Floor(e.MinX / size) - margin;
        var lastCol = Math.Max(firstCol + margin, (long)Math.Ceiling(e.MaxX / size) - 1 + margin);
        var firstRow = (long)Math.Floor(e.MinY / rowHeight) - margin;
        var lastRow = Math.Max(firstRow + margin, (long)Math.Ceiling(e.MaxY / rowHeight) - 1 + margin);

        var count = (lastCol - firstCol + 1) * (lastRow - firstRow + 1);
        if (maxCells > 0 && count > maxCells)
        {
            throw new PipeException($"The grid would have about {count:N0} cells, more than Max cells ({maxCells:N0}); choose a larger Cell size or raise Max cells");
        }
        return Generate(geometry, e, size, radius, rowHeight, shape, onlyIntersecting, firstCol, lastCol, firstRow, lastRow);
    }

    static private IEnumerable<Cell> Generate(IGeometry2D geometry, Envelope2D extent, double size, double radius, double rowHeight, GisGridShape shape,
        bool onlyIntersecting, long firstCol, long lastCol, long firstRow, long lastRow)
    {
        for (var row = firstRow; row <= lastRow; row++)
        {
            for (var col = firstCol; col <= lastCol; col++)
            {
                (double X, double Y)[] corners;
                if (shape == GisGridShape.Hexagon)
                {
                    var cx = (col + 0.5) * size + (Math.Abs(row) % 2 == 1 ? size / 2 : 0);
                    var cy = row * rowHeight;
                    corners = Enumerable.Range(0, 6)
                        .Select(k => (Math.PI / 180) * (90 + 60 * k))
                        .Select(a => (cx + radius * Math.Cos(a), cy + radius * Math.Sin(a)))
                        .ToArray();
                }
                else
                {
                    var x = col * size;
                    var y = row * size;
                    corners = [(x, y), (x + size, y), (x + size, y + size), (x, y + size)];
                }

                var cell = new Envelope2D(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Max(c => c.X), corners.Max(c => c.Y));
                if (!cell.Intersects(extent))
                {
                    continue;
                }
                var polygon = Polygon(corners);
                if (onlyIntersecting && !geometry.Intersects(polygon))
                {
                    continue;
                }
                yield return new Cell(row, col, polygon);
            }
        }
    }

    static private IGeometry2D Polygon((double X, double Y)[] corners)
    {
        var ring = new JsonArray();
        foreach (var (x, y) in corners.Append(corners[0]))
        {
            ring.Add(new JsonArray(Math.Round(x, 9), Math.Round(y, 9)));
        }
        return GisSpatial.Geometry(new JsonObject { ["type"] = "Polygon", ["coordinates"] = new JsonArray(ring) })!;
    }
}

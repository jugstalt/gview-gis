using gView.Framework.Geometry.Tiling;
using gView.Pipe.Abstraction;
using SpatialNET;
using System.Globalization;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

/// <summary>
/// The tiles of a gView tile cache that geometries touch (ADR 0013), with the grid of gView Server: resolution =
/// scale / (96 dpi / 0.0254), a geographic srs in degrees of a sphere of 6,378,137 m, column = floor((x - origin x) /
/// tile width), row counted down from the origin (upper left) or up (lower left); the same as gView.Cmd.RenderTileCache.
/// </summary>
static internal class GisTiles
{
    public const int BundleSize = 128;

    public readonly record struct Tile(int Row, int Col);

    public sealed record ScaleTiles(double Scale, IReadOnlyCollection<Tile> Tiles);

    static public double Resolution(double scale, bool geographic)
        => scale / (96.0 / 0.0254) * (geographic ? 180.0 / Math.PI / 6378137.0 : 1.0);

    /// <summary>
    /// The tiles of one scale that the geometries touch, widened by <paramref name="margin"/> tiles and cut to the
    /// extent of the cache. A tile counts when the geometry intersects it (widened by the margin), not only its envelope.
    /// <paramref name="maxTiles"/> stops before the candidate tiles are even tested.
    /// </summary>
    static public HashSet<Tile> Touched(GisTileCache cache, int epsg, GridOrientation orientation, double scale,
        IEnumerable<IGeometry2D> geometries, int margin, long maxTiles)
    {
        var (origin, resolution) = Grid(cache, epsg, orientation, scale);
        // rows by the tile width too, as Grid.TileRow of gView Server counts them
        double tileWidth = cache.TileWidth * resolution, tileHeight = tileWidth;
        var limits = Range(cache.Extents.TryGetValue(epsg, out var extent) ? extent : null, origin, tileWidth, tileHeight, orientation);

        var result = new HashSet<Tile>();
        foreach (var geometry in geometries)
        {
            var e = geometry.Envelope();
            if (e.IsEmpty)
            {
                continue;
            }
            var (row0, row1, col0, col1) = Range([e.MinX, e.MinY, e.MaxX, e.MaxY], origin, tileWidth, tileHeight, orientation)!.Value;
            row0 -= margin; row1 += margin; col0 -= margin; col1 += margin;
            if (limits is { } l)
            {
                row0 = Math.Max(row0, l.Row0); row1 = Math.Min(row1, l.Row1);
                col0 = Math.Max(col0, l.Col0); col1 = Math.Min(col1, l.Col1);
            }
            if (row1 < row0 || col1 < col0)
            {
                continue;
            }
            if ((long)(row1 - row0 + 1) * (col1 - col0 + 1) + result.Count > maxTiles)
            {
                throw new TooManyTilesException();
            }


            for (var row = row0; row <= row1; row++)
            {
                for (var col = col0; col <= col1; col++)
                {
                    if (!geometry.Intersects(TilePolygon(origin, tileWidth, tileHeight, orientation, row, col, margin)))
                    {
                        continue;
                    }
                    result.Add(new Tile(row, col));
                }
            }
        }
        return result;
    }

    /// <summary>The tiles of a box (minx, miny, maxx, maxy), cut to the extent of the cache.</summary>
    static public (int Row0, int Row1, int Col0, int Col1)? BoxRange(GisTileCache cache, int epsg, GridOrientation orientation, double scale, double[] box)
    {
        var (origin, resolution) = Grid(cache, epsg, orientation, scale);
        // rows by the tile width too, as Grid.TileRow of gView Server counts them
        double tileWidth = cache.TileWidth * resolution, tileHeight = tileWidth;
        var range = Range(box, origin, tileWidth, tileHeight, orientation)!.Value;
        if (Range(cache.Extents.TryGetValue(epsg, out var extent) ? extent : null, origin, tileWidth, tileHeight, orientation) is { } l)
        {
            range = (Math.Max(range.Row0, l.Row0), Math.Min(range.Row1, l.Row1), Math.Max(range.Col0, l.Col0), Math.Min(range.Col1, l.Col1));
        }
        return range.Row1 < range.Row0 || range.Col1 < range.Col0 ? null : range;
    }

    /// <summary>The first row (or column) of the compact bundle a tile lies in.</summary>
    static public int BundleStart(int index) => index < 0 ? 0 : (index >> 7) * BundleSize;

    /// <summary>A scale as the tile service reads it (invariant, round trip).</summary>
    static public string ScaleText(double scale) => scale.ToString("R", CultureInfo.InvariantCulture);

    static private ((double X, double Y) Origin, double Resolution) Grid(GisTileCache cache, int epsg, GridOrientation orientation, double scale)
    {
        var origins = orientation == GridOrientation.UpperLeft ? cache.OriginUpperLeft : cache.OriginLowerLeft;
        if (!origins.TryGetValue(epsg, out var origin))
        {
            throw new PipeException($"The tile cache has no origin for EPSG:{epsg}");
        }
        return (origin, Resolution(scale, cache.Geographic.TryGetValue(epsg, out var geographic) && geographic));
    }

    static private (int Row0, int Row1, int Col0, int Col1)? Range(double[]? box, (double X, double Y) origin, double tileWidth, double tileHeight,
        GridOrientation orientation)
    {
        if (box is not { Length: 4 } || box[2] < box[0] || box[3] < box[1])
        {
            return null;
        }
        int col0 = Column(box[0], origin, tileWidth), col1 = Column(box[2], origin, tileWidth);
        int rowA = Row(box[3], origin, tileHeight, orientation), rowB = Row(box[1], origin, tileHeight, orientation);
        return (Math.Min(rowA, rowB), Math.Max(rowA, rowB), col0, col1);
    }

    static private int Column(double x, (double X, double Y) origin, double tileWidth)
        => (int)Math.Floor((x - origin.X) / tileWidth);

    static private int Row(double y, (double X, double Y) origin, double tileHeight, GridOrientation orientation)
        => (int)Math.Floor((y - origin.Y) * (orientation == GridOrientation.UpperLeft ? -1.0 : 1.0) / tileHeight);

    // the tile, widened by the margin, so a geometry near a tile counts for it too
    static private IGeometry2D TilePolygon((double X, double Y) origin, double tileWidth, double tileHeight, GridOrientation orientation,
        int row, int col, int margin)
    {
        var minX = origin.X + (col - margin) * tileWidth;
        var maxX = origin.X + (col + 1 + margin) * tileWidth;
        double minY, maxY;
        if (orientation == GridOrientation.UpperLeft)
        {
            maxY = origin.Y - (row - margin) * tileHeight;
            minY = origin.Y - (row + 1 + margin) * tileHeight;
        }
        else
        {
            minY = origin.Y + (row - margin) * tileHeight;
            maxY = origin.Y + (row + 1 + margin) * tileHeight;
        }
        var ring = new JsonArray(new JsonArray(minX, minY), new JsonArray(maxX, minY), new JsonArray(maxX, maxY),
            new JsonArray(minX, maxY), new JsonArray(minX, minY));
        return GisSpatial.Geometry(new JsonObject { ["type"] = "Polygon", ["coordinates"] = new JsonArray(ring) })!;
    }

    public sealed class TooManyTilesException : Exception;
}

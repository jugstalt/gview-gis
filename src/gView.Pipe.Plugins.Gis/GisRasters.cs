using gView.DataSources.RasterNet;
using gView.Framework.Geometry.Extensions;
using gView.Pipe.Abstraction;
using RasterNet;
using System.Collections.Concurrent;
using System.Globalization;

namespace gView.Pipe.Plugins.Gis;

/// <summary>What a raster says about a place: no cell there, a cell without data, or a value.</summary>
internal enum GisCellState
{
    Outside,
    NoData,
    Value
}

/// <summary>A raster file of a folder of tiles, as far as its header tells (ADR 0015).</summary>
internal sealed record GisRasterTile(string Path, GeoTransform Transform, int Width, int Height, int? Srs)
{
    public Envelope Envelope => Transform.GetEnvelope(Width, Height);
}

/// <summary>
/// The tiles of the folders of Raster credentials, kept in memory per folder and pattern (ADR 0015): the headers are
/// read once, and again only for files whose size or time changed.
/// </summary>
static internal class GisRasterIndex
{
    private sealed record Entry(long Size, DateTime Time, GisRasterTile? Tile, string? Error);

    private sealed class Folder
    {
        public readonly object Lock = new();
        public Dictionary<string, Entry> Files = new(StringComparer.OrdinalIgnoreCase);
    }

    static private readonly ConcurrentDictionary<string, Folder> s_folders = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The tiles of a folder in path order, and the files that can't be read with the reason.</summary>
    static public (IReadOnlyList<GisRasterTile> Tiles, IReadOnlyList<string> Errors) Tiles(string path, string pattern, int? srs, CancellationToken cancellationToken)
    {
        var key = $"{System.IO.Path.GetFullPath(path)}|{pattern}|{srs}";
        var folder = s_folders.GetOrAdd(key, _ => new Folder());
        lock (folder.Lock)
        {
            var files = Directory.EnumerateFiles(path, pattern, SearchOption.AllDirectories)
                .Select(f => new FileInfo(f))
                .OrderBy(f => f.FullName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var known = folder.Files;
            var changed = files.Where(f => !known.TryGetValue(f.FullName, out var entry)
                                           || entry.Size != f.Length || entry.Time != f.LastWriteTimeUtc).ToList();
            var read = new ConcurrentDictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            Parallel.ForEach(changed, new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 8 },
                file => read[file.FullName] = Read(file, srs));

            var renewed = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                renewed[file.FullName] = read.TryGetValue(file.FullName, out var entry) ? entry : known[file.FullName];
            }
            folder.Files = renewed;

            return (files.Select(f => renewed[f.FullName].Tile).OfType<GisRasterTile>().ToList(),
                files.Where(f => renewed[f.FullName].Error is not null).Select(f => $"{f.Name}: {renewed[f.FullName].Error}").ToList());
        }
    }

    /// <summary>Forgets all folders, for tests.</summary>
    static public void Clear() => s_folders.Clear();

    static private Entry Read(FileInfo file, int? srs)
    {
        try
        {
            using var raster = Raster.Open(file.FullName);
            return new Entry(file.Length, file.LastWriteTimeUtc,
                new GisRasterTile(file.FullName, raster.GeoTransform, raster.Width, raster.Height, srs ?? GisRaster.SrsOf(raster, file)), null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            return new Entry(file.Length, file.LastWriteTimeUtc, null, ex.Message);
        }
    }
}

/// <summary>
/// One raster for a run of Raster Value (ADR 0015): a file, a URL or a folder of tiles read as one grid. Cells are
/// addressed by column and row of that grid; at a seam between tiles they come from the neighbour. Opened tiles stay
/// open until the run ends, and the cells read are kept in chunks.
/// </summary>
internal sealed class GisRaster : IDisposable
{
    private const int ChunkSize = 256;
    private const int MaxChunks = 64;
    public const int MaxClasses = 10_000;

    private readonly List<GisRasterTile> _tiles;
    private readonly Raster?[] _open;
    private readonly int _band;
    private readonly double? _noData;
    private readonly bool _single;

    // the tiles of a folder by bucket of the grid
    private readonly Dictionary<(long, long), List<int>> _buckets = new();
    private readonly double _bucketWidth, _bucketHeight;
    private int _lastTile = -1;

    private readonly Dictionary<(int Tile, int Column, int Row), LinkedListNode<(int Tile, int Column, int Row, double[] Cells)>> _chunks = new();
    private readonly LinkedList<(int Tile, int Column, int Row, double[] Cells)> _recent = new();

    private GisRaster(List<GisRasterTile> tiles, Raster? first, GeoTransform grid, long columns, long rows, int? srs, int band, double? noData, bool single)
    {
        _tiles = tiles;
        _open = new Raster?[tiles.Count];
        _open[0] = first;
        Grid = grid;
        Columns = columns;
        Rows = rows;
        Srs = srs;
        _band = band;
        _noData = noData;
        _single = single;

        if (!single)
        {
            _bucketWidth = tiles.Max(t => t.Envelope.Width);
            _bucketHeight = tiles.Max(t => t.Envelope.Height);
            for (var i = 0; i < tiles.Count; i++)
            {
                var e = tiles[i].Envelope;
                for (var bx = Bucket(e.MinX, _bucketWidth); bx <= Bucket(e.MaxX, _bucketWidth); bx++)
                {
                    for (var by = Bucket(e.MinY, _bucketHeight); by <= Bucket(e.MaxY, _bucketHeight); by++)
                    {
                        if (!_buckets.TryGetValue((bx, by), out var list))
                        {
                            _buckets[(bx, by)] = list = new List<int>();
                        }
                        list.Add(i);
                    }
                }
            }
        }
    }

    /// <summary>The grid of the cells: column and row to world coordinates of the raster's srs.</summary>
    public GeoTransform Grid { get; }

    public long Columns { get; }

    public long Rows { get; }

    /// <summary>The EPSG code of the raster, or null when it doesn't say and the credential doesn't either.</summary>
    public int? Srs { get; }

    /// <summary>The size of a cell, e.g. the default step of a profile.</summary>
    public double CellSize => Math.Sqrt(Math.Abs(Grid.Determinant));

    /// <summary>The tiles of a folder that were left out, with the reason.</summary>
    public IReadOnlyList<string> Skipped { get; private init; } = [];

    /// <summary>A raster file, the URL of a COG or a folder of tiles.</summary>
    /// <param name="band">The band from 1</param>
    static public GisRaster Open(string path, string? pattern, int? srs, int band, double? noData, CancellationToken cancellationToken)
    {
        if (band < 1)
        {
            throw new PipeException($"Band starts at 1, not {band}");
        }
        if (Directory.Exists(path))
        {
            return OpenFolder(path, string.IsNullOrWhiteSpace(pattern) ? "*.tif" : pattern.Trim(), srs, band, noData, cancellationToken);
        }

        Raster raster;
        FileInfo? file = null;
        if (RasterNetSettings.IsUrl(path, out var uri))
        {
            raster = Raster.Open(uri, RasterNetSettings.HttpOptions);
        }
        else
        {
            file = new FileInfo(path);
            if (!file.Exists)
            {
                throw new PipeException($"The raster '{path}' doesn't exist");
            }
            raster = Raster.Open(file.FullName);
        }

        try
        {
            CheckBand(raster, band, path);
            if (!raster.GeoTransform.IsInvertible)
            {
                throw new PipeException($"The raster '{path}' has no georeference (no GeoTIFF keys, no world file)");
            }
            var tile = new GisRasterTile(path, raster.GeoTransform, raster.Width, raster.Height, srs ?? SrsOf(raster, file));
            return new GisRaster([tile], raster, raster.GeoTransform, raster.Width, raster.Height, tile.Srs, band - 1, noData, single: true);
        }
        catch
        {
            raster.Dispose();
            throw;
        }
    }

    static private GisRaster OpenFolder(string path, string pattern, int? srs, int band, double? noData, CancellationToken cancellationToken)
    {
        var (all, errors) = GisRasterIndex.Tiles(path, pattern, srs, cancellationToken);
        var skipped = errors.ToList();

        // north-up tiles only; then the srs and cell size most of them have
        var usable = new List<GisRasterTile>();
        foreach (var tile in all)
        {
            if (!tile.Transform.IsNorthUp || !tile.Transform.IsInvertible)
            {
                skipped.Add($"{System.IO.Path.GetFileName(tile.Path)}: rotated or without georeference");
            }
            else
            {
                usable.Add(tile);
            }
        }
        if (usable.Count == 0)
        {
            throw new PipeException($"The folder '{path}' has no raster tiles matching {pattern}"
                                    + (skipped.Count > 0 ? $"; {string.Join("; ", skipped.Take(5))}" : ""));
        }

        static string Cell(double size) => size.ToString("G9", CultureInfo.InvariantCulture);
        var common = usable.GroupBy(t => (t.Srs, Width: Cell(t.Transform.XPerColumn), Height: Cell(-t.Transform.YPerRow)))
            .OrderByDescending(g => g.Count())
            .First().Key;
        var tiles = new List<GisRasterTile>();
        foreach (var tile in usable)
        {
            if (tile.Srs != common.Srs)
            {
                skipped.Add($"{System.IO.Path.GetFileName(tile.Path)}: srs {(tile.Srs is { } s ? $"EPSG:{s}" : "unknown")} instead of {(common.Srs is { } c ? $"EPSG:{c}" : "unknown")}");
            }
            else if (Cell(tile.Transform.XPerColumn) != common.Width || Cell(-tile.Transform.YPerRow) != common.Height)
            {
                skipped.Add($"{System.IO.Path.GetFileName(tile.Path)}: cell size {Cell(tile.Transform.XPerColumn)} x {Cell(-tile.Transform.YPerRow)} instead of {common.Width} x {common.Height}");
            }
            else
            {
                tiles.Add(tile);
            }
        }

        var first = Raster.Open(tiles[0].Path);
        try
        {
            CheckBand(first, band, tiles[0].Path);
        }
        catch
        {
            first.Dispose();
            throw;
        }

        var cellWidth = tiles[0].Transform.XPerColumn;
        var cellHeight = -tiles[0].Transform.YPerRow;
        var minX = tiles.Min(t => t.Envelope.MinX);
        var minY = tiles.Min(t => t.Envelope.MinY);
        var maxX = tiles.Max(t => t.Envelope.MaxX);
        var maxY = tiles.Max(t => t.Envelope.MaxY);
        var grid = GeoTransform.NorthUp(minX, maxY, cellWidth, cellHeight);
        var columns = (long)Math.Ceiling((maxX - minX) / cellWidth - 1e-6);
        var rows = (long)Math.Ceiling((maxY - minY) / cellHeight - 1e-6);

        return new GisRaster(tiles, first, grid, columns, rows, common.Srs, band - 1, noData, single: false) { Skipped = skipped };
    }

    static private void CheckBand(Raster raster, int band, string path)
    {
        if (band > raster.Bands.Count)
        {
            throw new PipeException($"The raster '{System.IO.Path.GetFileName(path)}' has {raster.Bands.Count} band(s), not band {band}");
        }
    }

    /// <summary>The EPSG code a raster declares: its GeoTIFF keys or .prj as RasterNet reads them, else gView's .prj, .wkt or .epsg.</summary>
    static internal int? SrsOf(Raster raster, FileInfo? file)
    {
        if (raster.Crs?.EpsgCode is int code and > 0)
        {
            return code;
        }
        if (file is null)
        {
            return null;
        }
        try
        {
            return GisSpatialReferences.Epsg(file.FileSpatialReference());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>The value at a point of the raster's srs: the cell under it, or between the four nearest cell centres.</summary>
    public (GisCellState State, double Value) Value(double x, double y, bool bilinear)
    {
        var (column, row) = Grid.WorldToPixel(x, y);
        var state = Cell((long)Math.Floor(column), (long)Math.Floor(row), out var value);
        if (state != GisCellState.Value || !bilinear)
        {
            return (state, value);
        }

        // the four cell centres around the point; cells without a value don't count, the others are weighted again
        var fc = column - 0.5;
        var fr = row - 0.5;
        var c0 = (long)Math.Floor(fc);
        var r0 = (long)Math.Floor(fr);
        var tx = fc - c0;
        var ty = fr - r0;
        double sum = 0, weights = 0;
        Add(c0, r0, (1 - tx) * (1 - ty));
        Add(c0 + 1, r0, tx * (1 - ty));
        Add(c0, r0 + 1, (1 - tx) * ty);
        Add(c0 + 1, r0 + 1, tx * ty);
        return (GisCellState.Value, weights > 0 ? sum / weights : value);

        void Add(long c, long r, double weight)
        {
            if (weight > 0 && Cell(c, r, out var v) == GisCellState.Value)
            {
                sum += v * weight;
                weights += weight;
            }
        }
    }

    /// <summary>
    /// The cells whose centre lies inside a polygon of the raster's srs (even-odd over all its rings, so holes are
    /// left out). Fails before reading when the cells around the polygon are more than <paramref name="maxCells"/>.
    /// </summary>
    public void Zonal(IReadOnlyList<IReadOnlyList<(double X, double Y)>> rings, long maxCells, Action<GisCellState, double> cell, CancellationToken cancellationToken)
    {
        if (!Grid.IsNorthUp)
        {
            throw new PipeException("Zonal statistics needs a north-up raster; this one is rotated");
        }

        var points = rings.SelectMany(r => r).ToList();
        if (points.Count == 0)
        {
            return;
        }
        var cellWidth = Grid.XPerColumn;
        var cellHeight = -Grid.YPerRow;
        var minX = points.Min(p => p.X);
        var maxX = points.Max(p => p.X);
        var minY = points.Min(p => p.Y);
        var maxY = points.Max(p => p.Y);

        var firstColumn = Math.Max(0, (long)Math.Floor((minX - Grid.X0) / cellWidth));
        var lastColumn = Math.Min(Columns - 1, (long)Math.Ceiling((maxX - Grid.X0) / cellWidth) - 1);
        var firstRow = Math.Max(0, (long)Math.Floor((Grid.Y0 - maxY) / cellHeight));
        var lastRow = Math.Min(Rows - 1, (long)Math.Ceiling((Grid.Y0 - minY) / cellHeight) - 1);
        if (lastColumn < firstColumn || lastRow < firstRow)
        {
            return;
        }
        var count = (lastColumn - firstColumn + 1) * (lastRow - firstRow + 1);
        if (count > maxCells)
        {
            throw new PipeException($"A polygon covers {count.ToString("N0", CultureInfo.InvariantCulture)} cells of the raster, more than Max cells ({maxCells.ToString("N0", CultureInfo.InvariantCulture)}); split it, e.g. with Grid of Geometry and Clip");
        }

        var edges = new List<(double X1, double Y1, double X2, double Y2)>();
        foreach (var ring in rings)
        {
            for (var i = 0; i < ring.Count; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % ring.Count];
                if (a.Y != b.Y)
                {
                    edges.Add((a.X, a.Y, b.X, b.Y));
                }
            }
        }

        var crossings = new List<double>();
        for (var row = firstRow; row <= lastRow; row++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var y = Grid.Y0 - (row + 0.5) * cellHeight;
            crossings.Clear();
            foreach (var (x1, y1, x2, y2) in edges)
            {
                if ((y1 <= y) != (y2 <= y))
                {
                    crossings.Add(x1 + (y - y1) * (x2 - x1) / (y2 - y1));
                }
            }
            crossings.Sort();
            for (var i = 0; i + 1 < crossings.Count; i += 2)
            {
                // the cells whose centre x lies in [from, to)
                var from = Math.Max(firstColumn, (long)Math.Ceiling((crossings[i] - Grid.X0) / cellWidth - 0.5));
                var to = Math.Min(lastColumn, (long)Math.Ceiling((crossings[i + 1] - Grid.X0) / cellWidth - 0.5) - 1);
                for (var column = from; column <= to; column++)
                {
                    var state = Cell(column, row, out var value);
                    cell(state, value);
                }
            }
        }
    }

    /// <summary>The cell at a column and row of the grid.</summary>
    public GisCellState Cell(long column, long row, out double value)
    {
        value = double.NaN;
        if (column < 0 || row < 0 || column >= Columns || row >= Rows)
        {
            return GisCellState.Outside;
        }

        int tile;
        int localColumn, localRow;
        if (_single)
        {
            tile = 0;
            localColumn = (int)column;
            localRow = (int)row;
        }
        else
        {
            var (x, y) = Grid.PixelToWorld(column + 0.5, row + 0.5);
            tile = FindTile(x, y, out localColumn, out localRow);
            if (tile < 0)
            {
                return GisCellState.Outside;
            }
        }

        var chunk = Chunk(tile, localColumn / ChunkSize, localRow / ChunkSize);
        var width = Math.Min(ChunkSize, _tiles[tile].Width - localColumn / ChunkSize * ChunkSize);
        value = chunk[(localRow % ChunkSize) * width + localColumn % ChunkSize];
        return double.IsNaN(value) ? GisCellState.NoData : GisCellState.Value;
    }

    private int FindTile(double x, double y, out int column, out int row)
    {
        if (_lastTile >= 0 && Inside(_lastTile, x, y, out column, out row))
        {
            return _lastTile;
        }
        if (_buckets.TryGetValue((Bucket(x, _bucketWidth), Bucket(y, _bucketHeight)), out var candidates))
        {
            foreach (var candidate in candidates)
            {
                if (Inside(candidate, x, y, out column, out row))
                {
                    _lastTile = candidate;
                    return candidate;
                }
            }
        }
        column = row = -1;
        return -1;
    }

    private bool Inside(int tile, double x, double y, out int column, out int row)
    {
        var t = _tiles[tile];
        var (c, r) = t.Transform.WorldToPixel(x, y);
        column = (int)Math.Floor(c);
        row = (int)Math.Floor(r);
        return column >= 0 && row >= 0 && column < t.Width && row < t.Height;
    }

    static private long Bucket(double value, double size) => (long)Math.Floor(value / size);

    // the cells of a chunk of a tile, NaN for no data; the chunks used last are kept
    private double[] Chunk(int tile, int chunkColumn, int chunkRow)
    {
        var key = (tile, chunkColumn, chunkRow);
        if (_chunks.TryGetValue(key, out var node))
        {
            _recent.Remove(node);
            _recent.AddFirst(node);
            return node.Value.Cells;
        }

        var raster = _open[tile] ??= Raster.Open(_tiles[tile].Path);
        var window = new Window(chunkColumn * ChunkSize, chunkRow * ChunkSize, 0, 0);
        window = new Window(window.Column, window.Row,
            Math.Min(ChunkSize, _tiles[tile].Width - window.Column), Math.Min(ChunkSize, _tiles[tile].Height - window.Row));
        var cells = new double[window.PixelCount];
        raster.Read<double>(_band, 0, window, cells, RasterNetSettings.ReadOptions);

        var band = raster.Bands[_band];
        var noData = _noData ?? band.NoData;
        var isFloat = band.DataType == RasterDataType.Float32;
        if (noData is { } nd)
        {
            for (var i = 0; i < cells.Length; i++)
            {
                if (cells[i] == nd || (isFloat && (float)cells[i] == (float)nd))
                {
                    cells[i] = double.NaN;
                }
            }
        }

        if (_recent.Count >= MaxChunks)
        {
            var last = _recent.Last!;
            _recent.RemoveLast();
            _chunks.Remove((last.Value.Tile, last.Value.Column, last.Value.Row));
        }
        _chunks[key] = _recent.AddFirst((tile, chunkColumn, chunkRow, cells));
        return cells;
    }

    public void Dispose()
    {
        for (var i = 0; i < _open.Length; i++)
        {
            _open[i]?.Dispose();
            _open[i] = null;
        }
        _chunks.Clear();
        _recent.Clear();
    }
}

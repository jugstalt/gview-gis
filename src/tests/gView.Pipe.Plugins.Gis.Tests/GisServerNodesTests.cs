using gView.Framework.Geometry.Tiling;
using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>Render Map and Seed Tile Cache against a fake gView Server (ADR 0013).</summary>
public sealed class GisServerNodesTests
{
    private const string CredentialId = "server";
    private static readonly Dictionary<string, object> Credentials = new() { [CredentialId] = new GisServerCredential { Url = "https://maps.example.com/gview-server", ClientId = "pipe", ClientSecret = "s" } };

    // a cache in EPSG:31256: origin upper left (-100000, 400000), 256 px tiles; at 1:1000 a tile is 67.73 m wide
    private static GisTileCache Cache(bool busy = false) => new()
    {
        EpsgCodes = [31256],
        Scales = [10000, 1000],
        Extents = new Dictionary<int, double[]> { [31256] = [-100000, 100000, 100000, 400000] },
        OriginUpperLeft = new Dictionary<int, (double X, double Y)> { [31256] = (-100000, 400000) },
        OriginLowerLeft = new Dictionary<int, (double X, double Y)> { [31256] = (-100000, 100000) },
        Geographic = new Dictionary<int, bool> { [31256] = false },
        UpperLeft = true,
        LowerLeft = true,
        Png = true
    };

    private static JsonObject Point(double x, double y, int id = 1) => new()
    {
        ["type"] = "Feature",
        ["id"] = id,
        ["geometry"] = new JsonObject { ["type"] = "Point", ["coordinates"] = new JsonArray(x, y) },
        ["properties"] = new JsonObject(),
        ["srs"] = 31256
    };

    private static JsonObject Square(double x, double y, double size, int id = 1) => new()
    {
        ["type"] = "Feature",
        ["id"] = id,
        ["geometry"] = new JsonObject
        {
            ["type"] = "Polygon",
            ["coordinates"] = new JsonArray(new JsonArray(new JsonArray(x, y), new JsonArray(x + size, y), new JsonArray(x + size, y + size), new JsonArray(x, y + size), new JsonArray(x, y)))
        },
        ["properties"] = new JsonObject { ["number"] = "123/4" },
        ["srs"] = 31256
    };

    #region Tiles

    [Theory]
    [InlineData(GridOrientation.UpperLeft, -26500.0, 205130.0, 1000.0)]
    [InlineData(GridOrientation.LowerLeft, -26500.0, 205130.0, 1000.0)]
    [InlineData(GridOrientation.UpperLeft, 12345.6, 399999.0, 10000.0)]
    public void TilesAreThoseOfGViewServer(GridOrientation orientation, double x, double y, double scale)
    {
        var cache = Cache();
        var origin = orientation == GridOrientation.UpperLeft ? cache.OriginUpperLeft[31256] : cache.OriginLowerLeft[31256];
        var grid = new Grid(new gView.Framework.Geometry.Point(origin.X, origin.Y), 256, 256, 96, orientation);
        var resolution = GisTiles.Resolution(scale, false);

        var point = GisSpatial.Geometry(Point(x, y)["geometry"])!;
        var tile = Assert.Single(GisTiles.Touched(cache, 31256, orientation, scale, [point], 0, 100));

        Assert.Equal(grid.TileRow(y, resolution), tile.Row);
        Assert.Equal(grid.TileColumn(x, resolution), tile.Col);
    }

    [Fact]
    public void GeographicTilesAreInDegreesOfTheSphere()
        => Assert.Equal(1000 / (96 / 0.0254) * 180 / Math.PI / 6378137, GisTiles.Resolution(1000, true), 15);

    [Fact]
    public void MarginAddsTheTilesAround()
    {
        var point = GisSpatial.Geometry(Point(-26500, 205130)["geometry"])!;

        Assert.Equal(9, GisTiles.Touched(Cache(), 31256, GridOrientation.UpperLeft, 1000, [point], 1, 100).Count);
    }

    [Fact]
    public void ADiagonalLineTouchesFewerTilesThanItsEnvelope()
    {
        // across 10 × 10 tiles of 1:1000; the envelope would be 100
        var line = GisSpatial.Geometry(new JsonObject { ["type"] = "LineString", ["coordinates"] = new JsonArray(new JsonArray(-26500.0, 205130.0), new JsonArray(-26500.0 + 677, 205130.0 - 677)) })!;

        var tiles = GisTiles.Touched(Cache(), 31256, GridOrientation.UpperLeft, 1000, [line], 0, 1000);

        Assert.InRange(tiles.Count, 10, 30);
    }

    [Fact]
    public void TooManyTilesStopBeforeTheyAreTested()
    {
        var square = GisSpatial.Geometry(Square(-30000, 200000, 10000)["geometry"])!;

        Assert.Throws<GisTiles.TooManyTilesException>(() => GisTiles.Touched(Cache(), 31256, GridOrientation.UpperLeft, 1000, [square], 0, 1000));
    }

    [Fact]
    public void TilesGoIntoBundlesOf128()
    {
        // rows 126 to 129 cross the border of two bundles
        var tiles = new GisTiles.ScaleTiles(1000, [new(126, 5), new(127, 5), new(128, 5), new(129, 6)]);

        var bundles = SeedTileCacheNode.Bundles(tiles).ToList();

        Assert.Equal([new SeedTileCacheNode.Unit(1000, 126, 127, 5, 5), new SeedTileCacheNode.Unit(1000, 128, 129, 5, 6)], bundles);
    }

    [Fact]
    public void ExplicitTilesGoInRunsOfColumns()
    {
        var tiles = new GisTiles.ScaleTiles(1000, [new(1, 1), new(1, 2), new(1, 3), new(1, 5), new(2, 1)]);

        var runs = SeedTileCacheNode.Runs(tiles).ToList();

        Assert.Equal([new SeedTileCacheNode.Unit(1000, 1, 1, 1, 3), new SeedTileCacheNode.Unit(1000, 1, 1, 5, 5), new SeedTileCacheNode.Unit(1000, 2, 2, 1, 1)], runs);
    }

    #endregion

    #region Seed Tile Cache

    [Fact]
    public async Task RenderMissingRendersTheBundlesWithTheirTiles()
    {
        var server = new FakeServer(Cache());

        var result = Assert.Single(await FakeNodeContext.RunAsync(new SeedTileCacheNode(server),
            new { credentialId = CredentialId, service = "cadastre", action = "renderMissing", minScale = 1000, maxScale = 1000 }, Credentials, Point(-26500, 205130)));

        Assert.Equal(["init/compact/ul/31256/png", "tile:render/compact/ul/31256/1000/2876/1084.png/2876|2879|1084|1087"], server.Requests);
        Assert.Equal(9L, (long)result["tiles"]!);
        Assert.Equal(1L, (long)result["rendered"]!);
        Assert.Equal(0L, (long)result["invalidated"]!);
    }

    [Fact]
    public async Task RefreshDropsTheBundlesAndRendersThemWhole()
    {
        var server = new FakeServer(Cache());

        var result = Assert.Single(await FakeNodeContext.RunAsync(new SeedTileCacheNode(server),
            new { credentialId = CredentialId, service = "cadastre", srs = 31256, maxScale = 1000 }, Credentials, Point(-26500, 205130)));

        Assert.Equal(["invalidate/compact/ul/31256/1000/2876-2878/1084-1086.png", "init/compact/ul/31256/png", "tile:render/compact/ul/31256/1000/2876/1084.png"], server.Requests);
        Assert.Equal(1L, (long)result["invalidated"]!);
        Assert.Equal("refresh", (string)result["action"]!);
    }

    [Fact]
    public async Task ABusyBundleIsLeftToTheRequestRenderingIt()
    {
        var server = new FakeServer(Cache()) { Busy = true };

        var result = Assert.Single(await FakeNodeContext.RunAsync(new SeedTileCacheNode(server),
            new { credentialId = CredentialId, service = "cadastre", maxScale = 1000 }, Credentials, Point(-26500, 205130)));

        Assert.DoesNotContain(server.Requests, r => r.StartsWith("tile:render", StringComparison.Ordinal));
        Assert.Equal(1L, (long)result["busy"]!);
        Assert.Equal(0L, (long)result["rendered"]!);
    }

    [Fact]
    public async Task InvalidateOnlyRendersNothing()
    {
        var server = new FakeServer(Cache());

        await FakeNodeContext.RunAsync(new SeedTileCacheNode(server),
            new { credentialId = CredentialId, service = "cadastre", action = "invalidateOnly", cacheFormat = "explicit", margin = 0 }, Credentials, Point(-26500, 205130));

        Assert.Equal(["invalidate/explicit/ul/31256/1000/2877/1085.png", "invalidate/explicit/ul/31256/10000/287/108.png"], server.Requests.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task TooManyTilesSendNothing()
    {
        var server = new FakeServer(Cache());

        var ex = await Assert.ThrowsAsync<PipeException>(() => FakeNodeContext.RunAsync(new SeedTileCacheNode(server),
            new { credentialId = CredentialId, service = "cadastre", area = "bbox", bbox = "-30000,200000,-20000,210000", maxTiles = 1000 }, Credentials));

        Assert.Contains("Max tiles", ex.Message);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task FailedRequestsFailTheNode()
    {
        var server = new FakeServer(Cache()) { FailRender = true };

        var ex = await Assert.ThrowsAsync<PipeException>(() => FakeNodeContext.RunAsync(new SeedTileCacheNode(server),
            new { credentialId = CredentialId, service = "cadastre", action = "renderMissing" }, Credentials, Point(-26500, 205130)));

        Assert.Contains("2 request(s)", ex.Message);
        Assert.Contains("rendering failed", ex.Message);
    }

    [Fact]
    public async Task ACompactCacheIsUpperLeft()
        => await Assert.ThrowsAsync<PipeException>(() => FakeNodeContext.RunAsync(new SeedTileCacheNode(new FakeServer(Cache())),
            new { credentialId = CredentialId, service = "cadastre", orientation = "lowerLeft" }, Credentials, Point(-26500, 205130)));

    #endregion

    #region Render Map

    [Fact]
    public async Task AMapPerItemAroundItsGeometry()
    {
        var server = new FakeServer(Cache());
        var context = new FakeNodeContext(new { credentialId = CredentialId, service = "cadastre", width = 1200, height = 800, margin = 10 },
            [Square(-26510, 205120, 30)], Credentials);

        var result = await new RenderMapNode(server).ExecuteAsync(context, CancellationToken.None);

        var item = Assert.Single(result.Outputs[PipePorts.Main]);
        var map = item.Binary["map"];
        Assert.Equal("map-1.png", map.FileName);
        Assert.Equal("image/png", map.MimeType);

        var request = Assert.Single(server.Maps);
        Assert.Equal(31256, request.Srs);
        // 30 m and 10 % on each side: 36 m high, stretched to 3:2
        Assert.Equal(-26495 - 27, request.Bbox[0], 6);
        Assert.Equal(205135 - 18, request.Bbox[1], 6);
        Assert.Equal(-26495 + 27, request.Bbox[2], 6);
        Assert.Equal("Polygon", (string)Assert.Single(request.HighlightGeometries!)["type"]!);
    }

    [Fact]
    public void APointIsShownAtThePointScale()
    {
        var bbox = RenderMapNode.Fit([100, 200, 100, 200], new RenderMapParameters { Width = 960, Height = 480, Dpi = 96, PointScale = 1000 }, false);

        // 960 px at 96 dpi are 10 inches, 254 m at 1:1000
        Assert.Equal(254, bbox[2] - bbox[0], 6);
        Assert.Equal(127, bbox[3] - bbox[1], 6);
    }

    [Fact]
    public async Task OneMapOfAFixedBoxWithObjectIds()
    {
        var server = new FakeServer(Cache());

        var result = Assert.Single(await FakeNodeContext.RunAsync(new RenderMapNode(server),
            new { credentialId = CredentialId, service = "cadastre", extent = "fixed", bbox = "-30000,200000,-20000,210000", srs = 31256, highlight = "objectIds", highlightLayer = "3", objectId = "{{ $json.id }}", layerFilters = "5=STATUS='open'", format = "jpg" },
            Credentials, new JsonObject { ["id"] = 4711 }, new JsonObject { ["id"] = 4712 }));

        Assert.Equal(2, (int)result["count"]!);
        Assert.Equal("map-1.jpg", (string)result["fileName"]!);
        var request = Assert.Single(server.Maps);
        Assert.Equal([-30000, 200000, -20000, 210000], request.Bbox);
        Assert.Equal([4711, 4712], request.Highlight!["3"]);
        Assert.Equal("STATUS='open'", request.LayerDefs!["5"]);
        Assert.Equal("jpg", request.Format);
    }

    [Fact]
    public async Task TooManyHighlightGeometriesFailBeforeTheRequest()
    {
        var server = new FakeServer(Cache());
        var items = Enumerable.Range(1, RenderMapNode.MaxHighlightFeatures + 1).Select(i => Point(-26500 + i, 205130, i)).ToArray();

        var ex = await Assert.ThrowsAsync<PipeException>(() => FakeNodeContext.RunAsync(new RenderMapNode(server),
            new { credentialId = CredentialId, service = "cadastre", extent = "allItems" }, Credentials, items));

        Assert.Contains("geometries to highlight", ex.Message);
        Assert.Empty(server.Maps);
    }

    [Fact]
    public async Task APdfAroundTheJpegOfTheServer()
    {
        var server = new FakeServer(Cache());
        var store = new TestBinaryStore();
        var context = new FakeNodeContext(new { credentialId = CredentialId, service = "cadastre", format = "pdf", title = "Parcel (123/4) Graz", dpi = 150, width = 300, height = 150 },
            [Square(-26510, 205120, 30)], Credentials) { BinaryStore = store };

        var result = await new RenderMapNode(server).ExecuteAsync(context, CancellationToken.None);

        var map = Assert.Single(result.Outputs[PipePorts.Main]).Binary["map"];
        Assert.Equal("map-1.pdf", map.FileName);
        Assert.Equal("jpg", Assert.Single(server.Maps).Format);
        using var stream = await store.OpenReadAsync(map);
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        var pdf = buffer.ToArray();
        var text = Encoding.Latin1.GetString(pdf);

        Assert.StartsWith("%PDF-1.4", text);
        Assert.EndsWith("%%EOF\n", text);
        // the server sent 300 × 150 px: 144 × 72 pt at 150 dpi, and the title above
        Assert.Contains("/Width 300 /Height 150 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode", text);
        Assert.Contains("/MediaBox [0 0 144 100]", text);
        Assert.Contains(@"(Parcel \(123/4\) Graz) Tj", text);
        // every offset of the xref table points at its object
        var xref = text.LastIndexOf("\nxref\n", StringComparison.Ordinal) + 1;
        var lines = text[xref..].Split('\n');
        var count = int.Parse(lines[1].Split(' ')[1], CultureInfo.InvariantCulture);
        for (var i = 1; i < count; i++)
        {
            var offset = int.Parse(lines[2 + i][..10], CultureInfo.InvariantCulture);
            Assert.StartsWith($"{i} 0 obj", text[offset..]);
        }
        Assert.Contains($"startxref\n{xref}\n", text);
    }

    [Fact]
    public void TheJpegHeaderGivesSizeAndComponents()
        => Assert.Equal(new GisPdf.JpegInfo(640, 480, 1), GisPdf.ReadJpeg(FakeServer.Jpeg(640, 480, 1)));

    #endregion

    private sealed class FakeServer(GisTileCache cache) : IGisServerConnector
    {
        public ConcurrentQueue<string> RequestQueue { get; } = new();
        public List<string> Requests => RequestQueue.ToList();
        public List<GisMapRequest> Maps { get; } = new();
        public bool Busy { get; init; }
        public bool FailRender { get; init; }

        public Task<IReadOnlyList<string>> GetServicesAsync(GisServerCredential credential, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<string>>(["cadastre"]);

        public Task<GisTileCache> GetTileCacheAsync(GisServerCredential credential, string service, CancellationToken cancellationToken)
            => Task.FromResult(cache);

        public Task<(byte[] Image, string ContentType)> GetMapAsync(GisServerCredential credential, string service, GisMapRequest request, CancellationToken cancellationToken)
        {
            Maps.Add(request);
            return Task.FromResult(request.Format == "jpg" ? (Jpeg(request.Width, request.Height, 3), "image/jpeg") : (new byte[] { 0x89, 0x50, 0x4E, 0x47 }, "image/png"));
        }

        public Task<string> TileRequestAsync(GisServerCredential credential, string service, string request, CancellationToken cancellationToken)
        {
            RequestQueue.Enqueue(request);
            if (FailRender && request.StartsWith("tile:render", StringComparison.Ordinal))
            {
                throw new PipeException("rendering failed");
            }
            return Task.FromResult(request.StartsWith("invalidate", StringComparison.Ordinal)
                ? Busy ? """{"deleted":0,"busy":1,"unit":"bundle"}""" : """{"deleted":1,"busy":0,"unit":"bundle"}"""
                : "");
        }

        // SOI, an APP0 to skip, the frame header (SOF0) and EOI: enough for the header reader
        static public byte[] Jpeg(int width, int height, int components)
            => [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xC0, 0x00, 0x11, 0x08, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, (byte)components,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xD9];
    }
}

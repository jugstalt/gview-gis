using gView.Framework.Core.Exceptions;
using gView.Framework.Core.MapServer;
using gView.GeoJsonService;
using gView.GeoJsonService.DTOs;
using gView.Interoperability.Server.TileService;
using gView.Server.EndPoints.GeoJsonService;
using System.Globalization;
using System.Linq;
using System.Text;
using Xunit;

namespace gView.Server.Tests;

/// <summary>What gView Server adds for Render Map and Seed Tile Cache of gView.Pipe (ADR 0013).</summary>
public class TileCacheAndHighlightTests
{
    [Theory]
    [InlineData("invalidate/compact/ul/31256/1000/0-127/0-127.png", true)]
    [InlineData("path=invalidate/explicit/ll/3857/500/4/5.jpg", true)]
    [InlineData("INVALIDATE/compact/ul/31256/1000/1/1.png", true)]
    [InlineData("tile:render/compact/ul/31256/1000/1/1.png", false)]
    [InlineData("init/compact/ul/31256/png", false)]
    [InlineData("", false)]
    public void OnlyInvalidateNeedsTheAccessTypeTileCache(string request, bool invalidate)
        => Assert.Equal(invalidate, TileServiceInterpreter.IsInvalidateRequest(request));

    [Fact]
    public void TileCacheIsAnAccessTypeOfItsOwn()
    {
        Assert.Equal(32, (int)AccessTypes.TileCache);
        Assert.Equal(32, (int)FolderAccessTypes.TileCache);
    }

    [Fact]
    public void HighlightFeaturesBecomeGeometries()
    {
        var geometries = GetMap.HighlightGeometries(Features(3, 4));

        Assert.Equal(3, geometries.Count);
        Assert.Empty(GetMap.HighlightGeometries(null));
    }

    [Fact]
    public void TooManyHighlightFeaturesAreRefused()
    {
        var ex = Assert.Throws<MapServerException>(() => GetMap.HighlightGeometries(Features(GetMapRequest.MaxHighlightFeatures + 1, 1)));

        Assert.Equal(413, ex.StatusCode);
    }

    [Fact]
    public void TooManyHighlightVerticesAreRefused()
    {
        // two lines of 60,000 vertices each
        var ex = Assert.Throws<MapServerException>(() => GetMap.HighlightGeometries(Features(2, 60_000)));

        Assert.Equal(413, ex.StatusCode);
    }

    private static FeatureCollection Features(int count, int vertices)
    {
        var json = new StringBuilder("{\"type\":\"FeatureCollection\",\"features\":[");
        for (var i = 0; i < count; i++)
        {
            json.Append(i > 0 ? "," : "").Append("{\"type\":\"Feature\",\"properties\":{},\"geometry\":{\"type\":\"LineString\",\"coordinates\":[");
            for (var v = 0; v < Math.Max(2, vertices); v++)
            {
                json.Append(v > 0 ? "," : "").Append(string.Create(CultureInfo.InvariantCulture, $"[{v},{i}]"));
            }
            json.Append("]}}");
        }
        json.Append("]}");
        return GeoJsonSerializer.Deserialize<FeatureCollection>(json.ToString())!;
    }
}

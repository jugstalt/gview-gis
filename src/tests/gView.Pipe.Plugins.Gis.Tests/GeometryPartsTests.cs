using gView.Pipe.Abstraction.Data;
using SpatialNET;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>The Geometry operations Split parts and Remove holes, on items and on feature sets.</summary>
public sealed class GeometryPartsTests
{
    private readonly Dictionary<string, object> _credentials = new();

    static private JsonArray Ring(double x, double y, double size)
        => new(new JsonArray(x, y), new JsonArray(x + size, y), new JsonArray(x + size, y + size), new JsonArray(x, y + size), new JsonArray(x, y));

    // two forests: one of 10 x 10 with a clearing of 2 x 2 and one of 5 x 5 far away; and a sliver of 0.1 x 0.1
    static private JsonObject Forests() => new()
    {
        ["type"] = "Feature",
        ["geometry"] = new JsonObject
        {
            ["type"] = "MultiPolygon",
            ["coordinates"] = new JsonArray(
                new JsonArray(Ring(0, 0, 10), Ring(4, 4, 2)),
                new JsonArray(Ring(100, 100, 5)),
                new JsonArray(Ring(200, 200, 0.1)))
        },
        ["properties"] = new JsonObject { ["landuse"] = "forest" },
        ["srs"] = 31256
    };

    static private double Area(JsonObject item) => GisSpatial.Geometry(item["geometry"])!.Area();

    [Fact]
    public async Task Split_parts_gives_an_item_per_part_with_its_holes()
    {
        var parts = await FakeNodeContext.RunAsync(new GeometryNode(), new { operation = "splitParts", property = "part" }, _credentials, Forests());

        Assert.Equal(3, parts.Count);
        Assert.Equal([96, 25, 0.01], parts.Select(p => Math.Round(Area(p), 6)));
        Assert.Equal([1, 2, 3], parts.Select(p => p["properties"]!["part"]!.GetValue<int>()));
        Assert.All(parts, p => Assert.Equal("Polygon", p["geometry"]!["type"]!.GetValue<string>()));
        Assert.All(parts, p => Assert.Equal("forest", p["properties"]!["landuse"]!.GetValue<string>()));
        Assert.Equal(2, ((JsonArray)parts[0]["geometry"]!["coordinates"]!).Count);   // shell and clearing
    }

    [Fact]
    public async Task Split_parts_drops_slivers_below_min_area()
    {
        var parts = await FakeNodeContext.RunAsync(new GeometryNode(), new { operation = "splitParts", minArea = 1 }, _credentials, Forests());

        Assert.Equal([96, 25], parts.Select(p => Math.Round(Area(p), 6)));
        Assert.Null(parts[0]["properties"]!["part"]);
    }

    [Fact]
    public async Task Split_parts_splits_lines_and_points_too()
    {
        var lines = new JsonObject
        {
            ["type"] = "Feature",
            ["geometry"] = new JsonObject { ["type"] = "MultiLineString", ["coordinates"] = new JsonArray(new JsonArray(new JsonArray(0, 0), new JsonArray(10, 0)), new JsonArray(new JsonArray(0, 5), new JsonArray(10, 5))) },
            ["properties"] = new JsonObject()
        };
        var points = new JsonObject
        {
            ["type"] = "Feature",
            ["geometry"] = new JsonObject { ["type"] = "MultiPoint", ["coordinates"] = new JsonArray(new JsonArray(1, 1), new JsonArray(2, 2), new JsonArray(3, 3)) },
            ["properties"] = new JsonObject()
        };
        var point = new JsonObject { ["type"] = "Feature", ["geometry"] = new JsonObject { ["type"] = "Point", ["coordinates"] = new JsonArray(7, 7) }, ["properties"] = new JsonObject() };

        var result = await FakeNodeContext.RunAsync(new GeometryNode(), new { operation = "splitParts" }, _credentials, lines, points, point);

        Assert.Equal(["LineString", "LineString", "Point", "Point", "Point", "Point"], result.Select(r => r["geometry"]!["type"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Remove_holes_fills_the_small_ones()
    {
        var bigHole = new JsonObject
        {
            ["type"] = "Feature",
            ["geometry"] = new JsonObject { ["type"] = "Polygon", ["coordinates"] = new JsonArray(Ring(0, 0, 100), Ring(10, 10, 2), Ring(50, 50, 30)) },
            ["properties"] = new JsonObject(),
            ["srs"] = 31256
        };

        var some = Assert.Single(await FakeNodeContext.RunAsync(new GeometryNode(), new { operation = "removeHoles", minArea = 10 }, _credentials, bigHole));
        var all = Assert.Single(await FakeNodeContext.RunAsync(new GeometryNode(), new { operation = "removeHoles" }, _credentials, bigHole));

        Assert.Equal(10_000 - 900, Area(some), 6);
        Assert.Equal(10_000, Area(all), 6);
    }

    [Fact]
    public async Task Split_parts_works_on_a_feature_set()
    {
        var store = new TestBinaryStore();
        var set = Assert.Single(await FakeNodeContext.RunItemsAsync(new FeatureSetNode(), new { operation = "fromItems" }, _credentials, store, new PipeItem(Forests())));

        var split = Assert.Single(await FakeNodeContext.RunItemsAsync(new GeometryNode(), new { operation = "splitParts", minArea = 1, property = "part" }, _credentials, store, set));
        var items = await FakeNodeContext.RunItemsAsync(new FeatureSetNode(), new { operation = "toItems" }, _credentials, store, split);

        Assert.Equal(2, split.Json["count"]!.GetValue<long>());
        Assert.Equal([1, 2], items.Select(i => i.Json["properties"]!["part"]!.GetValue<int>()));
    }
}

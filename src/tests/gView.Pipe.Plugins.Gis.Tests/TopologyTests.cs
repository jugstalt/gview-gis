using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Nodes;
using SpatialNET;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>Overlay areas of Spatial Aggregate and Check Topology on small geometries (ADR 0014).</summary>
public sealed class TopologyTests
{
    private static JsonObject Box(int id, double minX, double minY, double maxX, double maxY, string? zone = null, string? district = null)
    {
        var properties = new JsonObject();
        if (zone is not null)
        {
            properties["zone"] = zone;
        }
        if (district is not null)
        {
            properties["district"] = district;
        }
        return new JsonObject
        {
            ["type"] = "Feature",
            ["id"] = id,
            ["geometry"] = new JsonObject
            {
                ["type"] = "Polygon",
                ["coordinates"] = new JsonArray(new JsonArray(new JsonArray(minX, minY), new JsonArray(maxX, minY), new JsonArray(maxX, maxY), new JsonArray(minX, maxY), new JsonArray(minX, minY)))
            },
            ["properties"] = properties,
            ["srs"] = 31256
        };
    }

    private static JsonObject Line(int id, params double[] xy)
    {
        var coordinates = new JsonArray();
        for (var i = 0; i < xy.Length; i += 2)
        {
            coordinates.Add(new JsonArray(xy[i], xy[i + 1]));
        }
        return new JsonObject
        {
            ["type"] = "Feature",
            ["id"] = id,
            ["geometry"] = new JsonObject { ["type"] = "LineString", ["coordinates"] = coordinates },
            ["properties"] = new JsonObject(),
            ["srs"] = 31256
        };
    }

    private static JsonObject Point(int id, double x, double y) => new()
    {
        ["type"] = "Feature",
        ["id"] = id,
        ["geometry"] = new JsonObject { ["type"] = "Point", ["coordinates"] = new JsonArray(x, y) },
        ["properties"] = new JsonObject(),
        ["srs"] = 31256
    };

    // four boxes around a hole of 2 × 2 from (2, 2) to (4, 4)
    private static JsonObject[] Frame() => [Box(1, 0, 0, 6, 2), Box(2, 0, 4, 6, 6), Box(3, 0, 2, 2, 4), Box(4, 4, 2, 6, 4)];

    private static double Area(JsonObject feature) => GisSpatial.Geometry(feature["geometry"])!.Area();

    private static int[] Ids(JsonObject feature) => feature["properties"]!["ids"]!.AsArray().Select(i => (int)i!).ToArray();

    #region Overlay

    [Fact]
    public async Task TwoOverlappingZonesGiveThreePieces()
    {
        var pieces = await FakeNodeContext.RunAsync(new SpatialAggregateNode(), new { operation = "overlay" }, [], Box(1, 0, 0, 10, 10, "a"), Box(2, 5, 0, 15, 10, "b"));

        Assert.Equal(3, pieces.Count);
        var both = Assert.Single(pieces, p => (int)p["properties"]!["overlaps"]! == 2);
        Assert.Equal(50, Area(both), 6);
        Assert.Equal([1, 2], Ids(both));
        Assert.Equal(["a", "b"], both["properties"]!["sources"]!.AsArray().Select(s => (string)s!["properties"]!["zone"]!));
        Assert.All(pieces.Where(p => p != both), p => Assert.Equal(50, Area(p), 6));
    }

    [Fact]
    public async Task FirstTakesThePropertiesOfTheFirstPolygon()
    {
        var pieces = await FakeNodeContext.RunAsync(new SpatialAggregateNode(), new { operation = "overlay", overlayProperties = "first" }, [],
            Box(1, 0, 0, 10, 10, "a"), Box(2, 5, 0, 15, 10, "b"));

        var both = Assert.Single(pieces, p => (int)p["properties"]!["overlaps"]! == 2);
        Assert.Equal("a", (string)both["properties"]!["zone"]!);
        Assert.Null(both["properties"]!["sources"]);
    }

    [Fact]
    public async Task GapsComeOutWithTheirNeighbours()
    {
        var without = await FakeNodeContext.RunAsync(new SpatialAggregateNode(), new { operation = "overlay" }, [], Frame());
        var with = await FakeNodeContext.RunAsync(new SpatialAggregateNode(), new { operation = "overlay", gaps = true }, [], Frame());

        Assert.Equal(4, without.Count);
        var gap = Assert.Single(with, p => (int)p["properties"]!["overlaps"]! == 0);
        Assert.Equal(4, Area(gap), 6);
        Assert.Equal([1, 2, 3, 4], Ids(gap));
        Assert.Empty(gap["properties"]!["sources"]!.AsArray());
    }

    [Fact]
    public async Task EachGroupIsOverlaidByItself()
    {
        // the zones of district A don't overlap those of B, though they lie on top of each other
        var pieces = await FakeNodeContext.RunAsync(new SpatialAggregateNode(), new { operation = "overlay", groupBy = new[] { "district" }, overlayProperties = "none" }, [],
            Box(1, 0, 0, 10, 10, district: "A"), Box(2, 0, 0, 10, 10, district: "B"), Box(3, 5, 0, 15, 10, district: "B"));

        Assert.Equal(4, pieces.Count);
        Assert.Equal("A", (string)Assert.Single(pieces, p => (string)p["properties"]!["district"]! == "A")["properties"]!["district"]!);
        Assert.Equal([2, 3], Ids(Assert.Single(pieces, p => (int)p["properties"]!["overlaps"]! == 2)));
    }

    [Fact]
    public async Task LinesAndPointsGoNowhere()
    {
        var pieces = await FakeNodeContext.RunAsync(new SpatialAggregateNode(), new { operation = "overlay" }, [], Box(1, 0, 0, 10, 10), Line(2, 0, 0, 20, 20), Point(3, 1, 1));

        Assert.Equal([1], Ids(Assert.Single(pieces)));
    }

    [Fact]
    public async Task TooManyPolygonsFailBeforeTheOverlay()
        => await Assert.ThrowsAsync<PipeException>(() => FakeNodeContext.RunAsync(new SpatialAggregateNode(), new { operation = "overlay", maxFeatures = 2 }, [], Frame()));

    #endregion

    #region Check Topology

    private static async Task<IReadOnlyDictionary<string, List<JsonObject>>> CheckAsync(object parameters, JsonObject[] input, params JsonObject[] endPoints)
    {
        var context = new FakeNodeContext(parameters, new Dictionary<string, IReadOnlyList<JsonObject>>
        {
            [PipePorts.Main] = input,
            [CheckTopologyNode.EndPointsPort] = endPoints
        }, new Dictionary<string, object>());
        var result = await new CheckTopologyNode().ExecuteAsync(context, CancellationToken.None);
        return result.Outputs.ToDictionary(o => o.Key, o => o.Value.Select(i => i.Json).ToList());
    }

    private static string Rule(JsonObject issue) => (string)issue["properties"]!["rule"]!;

    private static (double X, double Y) At(JsonObject issue)
    {
        var point = Assert.IsAssignableFrom<IPoint2D>(GisSpatial.Geometry(issue["geometry"]));
        return (point.X, point.Y);
    }

    [Fact]
    public async Task OverlapsAreOneIssueForBothPolygons()
    {
        var result = await CheckAsync(new { overlaps = true }, [Box(1, 0, 0, 10, 10), Box(2, 5, 0, 15, 10), Box(3, 20, 0, 30, 10)]);

        var issue = Assert.Single(result[CheckTopologyNode.IssuesPort]);
        Assert.Equal("Overlaps", Rule(issue));
        Assert.Equal([1, 2], Ids(issue));
        Assert.Equal(50, (double)issue["properties"]!["area"]!, 6);
        Assert.Equal(2, result[CheckTopologyNode.InvalidPort].Count);
        Assert.Equal(["Overlaps"], result[CheckTopologyNode.InvalidPort][0]["properties"]!["topology_issues"]!.AsArray().Select(r => (string)r!));
        Assert.Equal(3, (int)Assert.Single(result[CheckTopologyNode.ValidPort])["id"]!);
    }

    [Fact]
    public async Task GapsAndMinArea()
    {
        var found = await CheckAsync(new { gaps = true }, Frame());
        var ignored = await CheckAsync(new { gaps = true, minArea = 5 }, Frame());

        var gap = Assert.Single(found[CheckTopologyNode.IssuesPort]);
        Assert.Equal("Gaps", Rule(gap));
        Assert.Equal(4, (double)gap["properties"]!["area"]!, 6);
        Assert.Equal([1, 2, 3, 4], Ids(gap));
        Assert.Empty(ignored[CheckTopologyNode.IssuesPort]);
    }

    [Fact]
    public async Task DanglesAndEndPointsThatExcuseThem()
    {
        var alone = await CheckAsync(new { dangles = true }, [Line(1, 0, 0, 10, 0)]);
        var inCabinet = await CheckAsync(new { dangles = true }, [Line(1, 0, 0, 10, 0)], Point(9, 0, 0));

        Assert.Equal(2, alone[CheckTopologyNode.IssuesPort].Count);
        Assert.Equal((10, 0), At(Assert.Single(inCabinet[CheckTopologyNode.IssuesPort])));
    }

    [Fact]
    public async Task AnUndershootIsTheGapToTheLine()
    {
        var result = await CheckAsync(new { undershoots = true, tolerance = 0.05 }, [Line(1, 0, 0, 10, 0), Line(2, 5, 0.03, 5, 5)]);

        var issue = Assert.Single(result[CheckTopologyNode.IssuesPort]);
        Assert.Equal("Undershoots", Rule(issue));
        Assert.Equal([1, 2], Ids(issue));
        Assert.Equal(0.03, (double)issue["properties"]!["length"]!, 9);
    }

    [Fact]
    public async Task AnOvershootIsThePieceBeyondTheLine()
    {
        var result = await CheckAsync(new { overshoots = true, tolerance = 0.05 }, [Line(1, 0, 0, 10, 0), Line(2, 5, -0.03, 5, 5)]);

        var issue = Assert.Single(result[CheckTopologyNode.IssuesPort]);
        Assert.Equal("Overshoots", Rule(issue));
        Assert.Equal([1, 2], Ids(issue));
        Assert.Equal(0.03, (double)issue["properties"]!["length"]!, 6);
    }

    [Fact]
    public async Task UndershootsAndOvershootsNeedATolerance()
        => await Assert.ThrowsAsync<PipeException>(() => CheckAsync(new { undershoots = true }, [Line(1, 0, 0, 10, 0)]));

    [Theory]
    [InlineData(5.0, -5.0, true)]    // a crossing
    [InlineData(5.0, 0.0, true)]     // a T: the end lies on the other line, which has no vertex there
    public async Task MissingNodes(double x, double y, bool missing)
    {
        var result = await CheckAsync(new { missingNodes = true }, [Line(1, 0, 0, 10, 0), Line(2, x, y, 5, 5)]);

        Assert.Equal(missing, result[CheckTopologyNode.IssuesPort].Count == 1);
        Assert.Equal((5, 0), At(Assert.Single(result[CheckTopologyNode.IssuesPort])));
    }

    [Fact]
    public async Task ANodeOfBothLinesIsNoIssue()
    {
        var result = await CheckAsync(new { missingNodes = true }, [Line(1, 0, 0, 5, 0, 10, 0), Line(2, 5, 0, 5, 5), Line(3, 10, 0, 10, 5)]);

        Assert.Empty(result[CheckTopologyNode.IssuesPort]);
    }

    [Fact]
    public async Task OverlappingLinesShareAPart()
    {
        var result = await CheckAsync(new { overlappingLines = true }, [Line(1, 0, 0, 10, 0), Line(2, 5, 0, 8, 0, 15, 0)]);

        var issue = Assert.Single(result[CheckTopologyNode.IssuesPort]);
        Assert.Equal("OverlappingLines", Rule(issue));
        Assert.Equal(5, (double)issue["properties"]!["length"]!, 9);
    }

    [Fact]
    public async Task PseudoNodes()
    {
        JsonObject[] split = [Line(1, 0, 0, 5, 0), Line(2, 5, 0, 10, 0)];

        var found = await CheckAsync(new { pseudoNodes = true }, split);
        var junction = await CheckAsync(new { pseudoNodes = true }, [.. split, Line(3, 5, 0, 5, 5)]);
        var valve = await CheckAsync(new { pseudoNodes = true }, split, Point(9, 5, 0));

        Assert.Equal((5, 0), At(Assert.Single(found[CheckTopologyNode.IssuesPort])));
        Assert.Empty(junction[CheckTopologyNode.IssuesPort]);
        Assert.Empty(valve[CheckTopologyNode.IssuesPort]);
    }

    [Fact]
    public async Task DuplicatesExactOrOnTheGrid()
    {
        var exact = await CheckAsync(new { duplicates = true }, [Point(1, 1, 1), Point(2, 1, 1), Point(3, 1.001, 1), Box(4, 0, 0, 1, 1), Box(5, 0, 0, 1, 1)]);
        var grid = await CheckAsync(new { duplicates = true, tolerance = 0.01 }, [Point(1, 1, 1), Point(2, 1, 1), Point(3, 1.001, 1)]);

        Assert.Equal([[1, 2], [4, 5]], exact[CheckTopologyNode.IssuesPort].Select(Ids));
        Assert.Equal([1, 2, 3], Ids(Assert.Single(grid[CheckTopologyNode.IssuesPort])));
    }

    [Fact]
    public async Task SetsInGiveSetsOut()
    {
        var store = new TestBinaryStore();
        var credentials = new Dictionary<string, object>();
        var set = Assert.Single(await FakeNodeContext.RunItemsAsync(new FeatureSetNode(), new { operation = "fromItems" }, credentials, store,
            [.. new[] { Box(1, 0, 0, 10, 10), Box(2, 5, 0, 15, 10), Box(3, 20, 0, 30, 10) }.Select(b => new Abstraction.Data.PipeItem(b))]));

        var outputs = await FakeNodeContext.RunItemsAsync(new CheckTopologyNode(), new { overlaps = true }, credentials, store,
            new Dictionary<string, IReadOnlyList<Abstraction.Data.PipeItem>> { [PipePorts.Main] = [set] });
        var invalid = await FakeNodeContext.RunItemsAsync(new FeatureSetNode(), new { operation = "toItems" }, credentials, store, Assert.Single(outputs[CheckTopologyNode.InvalidPort]));
        var issues = await FakeNodeContext.RunItemsAsync(new FeatureSetNode(), new { operation = "toItems" }, credentials, store, Assert.Single(outputs[CheckTopologyNode.IssuesPort]));

        Assert.Equal(1, Assert.Single(outputs[CheckTopologyNode.ValidPort]).Json["count"]!.GetValue<long>());
        Assert.Equal([1, 2], invalid.Select(i => i.Json["id"]!.GetValue<int>()));
        Assert.Equal("Overlaps", (string)Assert.Single(issues).Json["properties"]!["rule"]!);
    }

    [Fact]
    public async Task MaxIssuesStopsTheRun()
        => await Assert.ThrowsAsync<PipeException>(() => CheckAsync(new { dangles = true, maxIssues = 3 }, [Line(1, 0, 0, 1, 0), Line(2, 0, 5, 1, 5)]));

    [Fact]
    public async Task ARuleIsNeeded()
        => await Assert.ThrowsAsync<PipeException>(() => CheckAsync(new { }, [Line(1, 0, 0, 1, 0)]));

    #endregion
}

using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Nodes;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>Relations, Unmatched, k nearest, snapping and noding of Spatial Join, Spatial Aggregate and Geometry (ADR 0011).</summary>
public class SpatialRelationsTests
{
    static private JsonObject Feature(string geometry, string properties = "{}", int? srs = 31256)
        => new()
        {
            ["type"] = "Feature",
            ["geometry"] = JsonNode.Parse(geometry),
            ["properties"] = JsonNode.Parse(properties),
            ["srs"] = srs
        };

    static private string N(double value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    static private JsonObject Point(double x, double y, string properties = "{}")
        => Feature($$"""{"type":"Point","coordinates":[{{N(x)}},{{N(y)}}]}""", properties);

    static private JsonObject Line(string coordinates, string properties = "{}")
        => Feature($$"""{"type":"LineString","coordinates":{{coordinates}}}""", properties);

    static private JsonObject Square(double x, double y, double size, string properties = "{}")
        => Feature($$"""{"type":"Polygon","coordinates":[[[{{N(x)}},{{N(y)}}],[{{N(x + size)}},{{N(y)}}],[{{N(x + size)}},{{N(y + size)}}],[{{N(x)}},{{N(y + size)}}],[{{N(x)}},{{N(y)}}]]]}""", properties);

    static private async Task<IReadOnlyDictionary<string, List<JsonObject>>> JoinPortsAsync(object parameters, JsonObject[] main, JsonObject[] overlay)
    {
        var context = new FakeNodeContext(parameters, new Dictionary<string, IReadOnlyList<JsonObject>>
        {
            [PipePorts.Main] = main,
            [SpatialJoinNode.OverlayPort] = overlay
        }, new Dictionary<string, object>());
        var result = await new SpatialJoinNode().ExecuteAsync(context, CancellationToken.None);
        return result.Outputs.ToDictionary(o => o.Key, o => o.Value.Select(i => i.Json).ToList());
    }

    static private async Task<List<JsonObject>> JoinAsync(object parameters, JsonObject[] main, JsonObject[] overlay)
        => (await JoinPortsAsync(parameters, main, overlay))[PipePorts.Main];

    static private Task<List<JsonObject>> AggregateAsync(object parameters, params JsonObject[] input)
        => FakeNodeContext.RunAsync(new SpatialAggregateNode(), parameters, new Dictionary<string, object>(), input);

    static private string Name(JsonObject feature) => feature["properties"]!["name"]!.GetValue<string>();

    static private string Coordinates(JsonObject feature) => feature["geometry"]!["coordinates"]!.ToJsonString();

    #region Relations

    [Fact]
    public async Task Touches_finds_only_neighbours_and_overlaps_only_partial_overlaps()
    {
        JsonObject[] main = [Square(10, 0, 10, """{"name":"beside"}"""), Square(5, 0, 10, """{"name":"overlapping"}"""),
            Square(2, 2, 5, """{"name":"inside"}"""), Square(50, 0, 10, """{"name":"far"}""")];
        JsonObject[] overlay = [Square(0, 0, 10, """{"zone":"A"}""")];

        var touches = await JoinAsync(new { relation = "touches", unmatched = "drop" }, main, overlay);
        var overlaps = await JoinAsync(new { relation = "overlaps", unmatched = "drop" }, main, overlay);
        var within = await JoinAsync(new { relation = "within", unmatched = "drop" }, main, overlay);

        Assert.Equal(["beside"], touches.Select(Name));
        Assert.Equal(["overlapping"], overlaps.Select(Name));
        Assert.Equal(["inside"], within.Select(Name));
    }

    [Fact]
    public async Task Crosses_finds_lines_running_through_a_boundary()
    {
        JsonObject[] main = [Line("[[-5,5],[5,5]]", """{"name":"through"}"""), Line("[[2,2],[8,8]]", """{"name":"inside"}"""), Line("[[20,0],[30,0]]", """{"name":"far"}""")];

        var crosses = await JoinAsync(new { relation = "crosses", unmatched = "drop" }, main, [Square(0, 0, 10)]);

        Assert.Equal(["through"], crosses.Select(Name));
    }

    [Fact]
    public async Task Equals_ignores_the_start_of_the_ring()
    {
        var shifted = Feature("""{"type":"Polygon","coordinates":[[[10,0],[10,10],[0,10],[0,0],[10,0]]]}""", """{"name":"same"}""");

        var equal = await JoinAsync(new { relation = "equalTo", unmatched = "drop" }, [shifted, Square(0, 0, 11, """{"name":"bigger"}""")], [Square(0, 0, 10)]);

        Assert.Equal(["same"], equal.Select(Name));
    }

    [Fact]
    public async Task Covered_by_counts_a_point_on_the_boundary_and_within_does_not()
    {
        JsonObject[] main = [Point(10, 5, """{"name":"on the line"}"""), Point(5, 5, """{"name":"inside"}""")];

        var coveredBy = await JoinAsync(new { relation = "coveredBy", unmatched = "drop" }, main, [Square(0, 0, 10)]);
        var within = await JoinAsync(new { relation = "within", unmatched = "drop" }, main, [Square(0, 0, 10)]);
        var covers = await JoinAsync(new { relation = "covers", unmatched = "drop" }, [Square(0, 0, 10, """{"name":"parcel"}""")], [Point(10, 5)]);

        Assert.Equal(["on the line", "inside"], coveredBy.Select(Name));
        Assert.Equal(["inside"], within.Select(Name));
        Assert.Equal(["parcel"], covers.Select(Name));
    }

    #endregion

    #region Unmatched

    [Fact]
    public async Task Unmatched_output_gets_the_features_without_a_partner()
    {
        var outputs = await JoinPortsAsync(new { relation = "intersects", unmatched = "output" },
            [Point(5, 5, """{"name":"in"}"""), Point(50, 50, """{"name":"out"}""")], [Square(0, 0, 10, """{"zone":"A"}""")]);

        Assert.Equal(["in"], outputs[PipePorts.Main].Select(Name));
        var unmatched = Assert.Single(outputs[SpatialJoinNode.UnmatchedPort]);
        Assert.Equal("out", Name(unmatched));
        Assert.Null(unmatched["properties"]!["join_zone"]);
    }

    [Fact]
    public async Task Unmatched_keep_and_drop()
    {
        JsonObject[] main = [Point(5, 5, """{"name":"in"}"""), Point(50, 50, """{"name":"out"}""")];

        var kept = await JoinAsync(new { unmatched = "keep" }, main, [Square(0, 0, 10)]);
        var dropped = await JoinAsync(new { unmatched = "drop" }, main, [Square(0, 0, 10)]);

        Assert.Equal(["in", "out"], kept.Select(Name));
        Assert.Equal(["in"], dropped.Select(Name));
    }

    [Fact]
    public void Version_1_keep_unmatched_becomes_unmatched()
    {
        var node = new SpatialJoinNode();

        var dropped = node.MigrateParameters(1, new JsonObject { ["keepUnmatched"] = false });
        var kept = node.MigrateParameters(1, new JsonObject { ["keepUnmatched"] = true });

        Assert.Equal("drop", dropped["unmatched"]!.GetValue<string>());
        Assert.Equal("keep", kept["unmatched"]!.GetValue<string>());
        Assert.False(dropped.ContainsKey("keepUnmatched"));
    }

    [Fact]
    public void The_unmatched_port_shows_only_with_output_on_join_and_locate()
    {
        var node = new SpatialJoinNode();

        Assert.Equal(2, node.GetOutputs(new JsonObject { ["unmatched"] = "output" }).Count);
        Assert.Equal(2, node.GetOutputs(new JsonObject { ["operation"] = "locateAlongLine", ["unmatched"] = "output" }).Count);
        Assert.Single(node.GetOutputs(new JsonObject { ["unmatched"] = "keep" }));
        Assert.Single(node.GetOutputs(new JsonObject { ["operation"] = "clip", ["unmatched"] = "output" }));
        Assert.Equal(2, node.GetInputs(new JsonObject()).Count);
    }

    #endregion

    #region Nearest

    [Fact]
    public async Task Nearest_gives_k_matches_with_distance_and_rank_and_ties_in_overlay_order()
    {
        var result = await JoinAsync(new { relation = "nearest", count = 2 },
            [Point(0, 0, """{"name":"house"}""")],
            [Point(20, 0, """{"hydrant":"C"}"""), Point(10, 0, """{"hydrant":"A"}"""), Point(0, 10, """{"hydrant":"B"}""")]);

        Assert.Equal(2, result.Count);
        Assert.Equal("A", result[0]["properties"]!["join_hydrant"]!.GetValue<string>());
        Assert.Equal("B", result[1]["properties"]!["join_hydrant"]!.GetValue<string>());
        Assert.Equal([1, 2], result.Select(r => r["properties"]!["join_rank"]!.GetValue<int>()));
        Assert.All(result, r => Assert.Equal(10, r["properties"]!["join_distance"]!.GetValue<double>(), 9));
    }

    [Fact]
    public async Task Nearest_of_a_line_searches_the_index_exactly()
    {
        var overlay = Enumerable.Range(0, 200).Select(i => Point(1000 + i * 10, 1000, $$"""{"id":{{i}}}""")).Append(Point(5, 5, """{"id":-1}""")).ToArray();

        var result = Assert.Single(await JoinAsync(new { relation = "nearest" }, [Line("[[0,0],[0,10]]", """{"name":"main"}""")], overlay));

        Assert.Equal(-1, result["properties"]!["join_id"]!.GetValue<int>());
        Assert.Equal(5, result["properties"]!["join_distance"]!.GetValue<double>(), 9);
    }

    [Fact]
    public async Task Nearest_beyond_max_distance_is_unmatched()
    {
        var outputs = await JoinPortsAsync(new { relation = "nearest", count = 3, maxDistance = 15, unmatched = "output" },
            [Point(0, 0, """{"name":"near"}"""), Point(500, 0, """{"name":"far"}""")],
            [Point(10, 0), Point(30, 0)]);

        var near = Assert.Single(outputs[PipePorts.Main]);
        Assert.Equal("near", Name(near));
        Assert.Equal("far", Name(Assert.Single(outputs[SpatialJoinNode.UnmatchedPort])));
    }

    #endregion

    #region Snap and Cut

    [Fact]
    public async Task Snap_ends_moves_the_loose_end_onto_the_main_line()
    {
        var result = Assert.Single(await JoinAsync(new { operation = "snap", tolerance = 0.05, snapTo = "ends" },
            [Line("[[0,0],[9.97,0]]", """{"name":"connection"}""")], [Line("[[10,-5],[10,5]]")]));

        Assert.Equal("[[0,0],[10,0]]", Coordinates(result));
        Assert.True(result["properties"]!["join_snapped"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Snap_vertices_moves_a_parcel_onto_its_neighbour_and_leaves_far_ones()
    {
        var result = await JoinAsync(new { operation = "snap", tolerance = 0.05 },
            [Square(10.02, 0, 10, """{"name":"new"}"""), Square(50, 0, 10, """{"name":"far"}""")], [Square(0, 0, 10)]);

        Assert.Equal(2, result.Count);
        Assert.Contains("[10,0]", Coordinates(result[0]));
        Assert.True(result[0]["properties"]!["join_snapped"]!.GetValue<bool>());
        Assert.False(result[1]["properties"]!["join_snapped"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Snap_needs_a_tolerance_and_a_projected_srs()
    {
        await Assert.ThrowsAsync<PipeException>(() => JoinAsync(new { operation = "snap" }, [Line("[[0,0],[9.97,0]]")], [Line("[[10,-5],[10,5]]")]));
        await Assert.ThrowsAsync<PipeException>(() => JoinAsync(new { operation = "snap", tolerance = 0.05 },
            [Feature("""{"type":"Point","coordinates":[0,0]}""", srs: 4326)], [Feature("""{"type":"Point","coordinates":[0,0]}""", srs: 4326)]));
    }

    [Fact]
    public async Task Cut_splits_lines_at_overlay_points_within_the_tolerance()
    {
        var pieces = await JoinAsync(new { operation = "cut", tolerance = 0.05 },
            [Line("[[0,0],[10,0]]", """{"name":"main"}""")], [Point(3, 0), Point(7, 0.01), Point(5, 3)]);

        Assert.Equal(["[[0,0],[3,0]]", "[[3,0],[7,0]]", "[[7,0],[10,0]]"], pieces.Select(Coordinates));
        Assert.All(pieces, p => Assert.Equal("main", Name(p)));
    }

    #endregion

    #region Aggregate

    [Fact]
    public async Task Node_lines_splits_crossing_lines_with_part()
    {
        var result = await AggregateAsync(new { operation = "nodeLines" },
            Line("[[0,5],[10,5]]", """{"name":"A"}"""), Line("[[5,0],[5,10]]", """{"name":"B"}"""));

        Assert.Equal(4, result.Count);
        Assert.Equal(["A", "A", "B", "B"], result.Select(Name));
        Assert.Equal([1, 2, 1, 2], result.Select(r => r["properties"]!["part"]!.GetValue<int>()));
        Assert.Equal("[[0,5],[5,5]]", Coordinates(result[0]));
    }

    [Fact]
    public async Task Node_lines_splits_at_a_t_junction_and_leaves_lines_meeting_at_ends()
    {
        var junction = await AggregateAsync(new { operation = "nodeLines" },
            Line("[[0,0],[10,0]]", """{"name":"main"}"""), Line("[[5,0],[5,5]]", """{"name":"branch"}"""));
        var ends = await AggregateAsync(new { operation = "nodeLines" },
            Line("[[0,0],[10,0]]", """{"name":"A"}"""), Line("[[10,0],[10,5]]", """{"name":"B"}"""));

        Assert.Equal(["main", "main", "branch"], junction.Select(Name));
        Assert.Equal(2, ends.Count);
        Assert.All(ends, e => Assert.Null(e["properties"]!["part"]));
    }

    [Fact]
    public async Task Node_lines_with_a_tolerance_closes_undershoots()
    {
        var result = await AggregateAsync(new { operation = "nodeLines", tolerance = 0.05 },
            Line("[[0,0],[10,0]]", """{"name":"main"}"""), Line("[[5,0.03],[5,5]]", """{"name":"branch"}"""));

        Assert.Equal(["main", "main", "branch"], result.Select(Name));
        Assert.Equal("[[5,0],[5,5]]", Coordinates(result[2]));
    }

    [Fact]
    public async Task Node_lines_passes_polygons_through()
    {
        var result = await AggregateAsync(new { operation = "nodeLines" }, Square(0, 0, 10, """{"name":"parcel"}"""), Line("[[-5,5],[15,5]]", """{"name":"line"}"""));

        Assert.Equal(["parcel", "line"], result.Select(Name));
    }

    [Fact]
    public async Task Snap_together_moves_later_features_onto_earlier_ones()
    {
        var result = await AggregateAsync(new { operation = "snapTogether", tolerance = 0.05 },
            Square(0, 0, 10, """{"name":"first"}"""), Square(10.02, 0, 10, """{"name":"second"}"""));

        Assert.Equal("[[[0,0],[10,0],[10,10],[0,10],[0,0]]]", Coordinates(result[0]));
        Assert.Contains("[10,0]", Coordinates(result[1]));
        Assert.DoesNotContain("10.02", Coordinates(result[1]));
    }

    [Fact]
    public async Task Snap_together_needs_a_tolerance()
        => await Assert.ThrowsAsync<PipeException>(() => AggregateAsync(new { operation = "snapTogether" }, Square(0, 0, 10), Square(10.02, 0, 10)));

    #endregion

    #region Geometry

    [Fact]
    public async Task Snap_to_grid_rounds_the_coordinates()
    {
        var result = Assert.Single(await FakeNodeContext.RunAsync(new GeometryNode(), new { operation = "snapToGrid", gridSize = 0.01 },
            new Dictionary<string, object>(), Line("[[1.234,5.678],[3.001,4.999]]")));

        Assert.Equal("[[1.23,5.68],[3,5]]", Coordinates(result));
    }

    #endregion
}

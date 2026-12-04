using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Abstraction.Workflows;
using gView.Pipe.Plugins.Gis.FeatureSets;
using SpatialNET;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>Reproject, bounding box, vertices and grid of Geometry, the node Geometry Fields and Validate Geometry (ADR 0009).</summary>
public sealed class GeometryConversionTests
{
    private readonly Dictionary<string, object> _credentials = new();
    private readonly TestBinaryStore _store = new();

    static private JsonObject Feature(string geometry, string properties = "{}", int? srs = 31256)
        => new()
        {
            ["type"] = "Feature",
            ["geometry"] = geometry == "null" ? null : JsonNode.Parse(geometry),
            ["properties"] = JsonNode.Parse(properties),
            ["srs"] = srs
        };

    static private JsonObject Square(double x, double y, double size, int? srs = 31256)
        => Feature($$"""{"type":"Polygon","coordinates":[[[{{x}},{{y}}],[{{x + size}},{{y}}],[{{x + size}},{{y + size}}],[{{x}},{{y + size}}],[{{x}},{{y}}]]]}""", srs: srs);

    static private Task<List<JsonObject>> GeometryAsync(object parameters, params JsonObject[] input)
        => FakeNodeContext.RunAsync(new GeometryNode(), parameters, new Dictionary<string, object>(), input);

    static private Task<List<JsonObject>> FieldsAsync(object parameters, params JsonObject[] input)
        => FakeNodeContext.RunAsync(new GeometryFieldsNode(), parameters, new Dictionary<string, object>(), input);

    static private Task<IReadOnlyDictionary<string, List<JsonObject>>> ValidateAsync(object parameters, params JsonObject[] input)
        => FakeNodeContext.RunPortsAsync(new ValidateGeometryNode(), parameters, new Dictionary<string, object>(), input);

    static private double[] Xy(JsonObject feature)
        => feature["geometry"]!["coordinates"]!.AsArray().Select(c => c!.GetValue<double>()).ToArray();

    static private string Property(JsonObject feature, string name) => feature["properties"]![name]!.ToString();

    /// <summary>A set of plain records, as the SQL node or a CSV file give them.</summary>
    private async Task<PipeItem> SetAsync(params JsonObject[] records)
    {
        var context = new FakeNodeContext(new { }, Array.Empty<JsonObject>(), _credentials) { BinaryStore = _store };
        await using var writer = await TestRecordSets.Instance.CreateAsync(context);
        foreach (var record in records)
        {
            writer.Add(new PipeRecord(record));
        }
        return await writer.CompleteAsync();
    }

    /// <summary>The records of a set as JSON, binary fields named by their type.</summary>
    private async Task<List<(JsonObject Json, IReadOnlyCollection<string> Binary)>> RecordsAsync(PipeItem set)
    {
        var context = new FakeNodeContext(new { }, Array.Empty<JsonObject>(), _credentials) { BinaryStore = _store };
        var records = new List<(JsonObject, IReadOnlyCollection<string>)>();
        await foreach (var record in TestRecordSets.Instance.ReadAsync(context, [set]))
        {
            records.Add((record.Json, record.Binary.Keys.ToList()));
        }
        return records;
    }

    #region Geometry

    [Fact]
    public async Task Reproject_goes_there_and_back_and_sets_the_srs()
    {
        var wgs84 = Assert.Single(await GeometryAsync(new { operation = "reproject", targetSrs = 4326 }, Feature("""{"type":"Point","coordinates":[0,340000]}""")));
        Assert.Equal(4326, wgs84["srs"]!.GetValue<int>());
        var lonLat = Xy(wgs84);
        Assert.InRange(lonLat[0], 16.3, 16.4);   // the central meridian of M34 is 16°20'
        Assert.InRange(lonLat[1], 48, 48.5);

        var back = Assert.Single(await GeometryAsync(new { operation = "reproject", targetSrs = "EPSG:31256" }, wgs84));
        // to the millimetre: the managed transformation of gView isn't exact to the last digit
        Assert.Equal(0, Xy(back)[0], 0.001);
        Assert.Equal(340000, Xy(back)[1], 0.001);
    }

    [Fact]
    public async Task Reproject_keeps_the_points_of_a_multipoint()
    {
        var wgs84 = Assert.Single(await GeometryAsync(new { operation = "reproject", targetSrs = 4326 },
            Feature("""{"type":"MultiPoint","coordinates":[[0,340000],[1000,341000]]}""")));

        var points = wgs84["geometry"]!["coordinates"]!.AsArray();
        Assert.Equal(2, points.Count);
        Assert.InRange(points[0]![0]!.GetValue<double>(), 16.3, 16.4);
        Assert.True(points[1]![0]!.GetValue<double>() > points[0]![0]!.GetValue<double>());
    }

    [Fact]
    public async Task The_map_preview_projects_like_Reproject_and_leaves_broken_geometries_null()
    {
        var point = Feature("""{"type":"Point","coordinates":[0,340000]}""");
        var square = Square(0, 340000, 1000);
        var reprojected = await GeometryAsync(new { operation = "reproject", targetSrs = 4326 }, point, square);

        var preview = new GisGeometryPreview();
        Assert.True(preview.CanProject(31256));
        Assert.False(preview.CanProject(999999));

        var projected = preview.ToWgs84(
            [(JsonObject)point["geometry"]!, (JsonObject)square["geometry"]!, new JsonObject { ["type"] = "Point" }], 31256);

        Assert.Equal(3, projected.Count);
        Assert.Equal(Xy(reprojected[0])[0], projected[0]!["coordinates"]![0]!.GetValue<double>(), 9);
        Assert.Equal(Xy(reprojected[0])[1], projected[0]!["coordinates"]![1]!.GetValue<double>(), 9);
        Assert.Equal(reprojected[1]["geometry"]!.ToJsonString(), projected[1]!.ToJsonString());
        Assert.Null(projected[2]);
        // an srs gView doesn't know gives nulls, no error
        Assert.All(preview.ToWgs84([(JsonObject)point["geometry"]!], 999999), Assert.Null);
    }

    [Fact]
    public async Task Reproject_needs_a_source_srs_and_never_guesses()
    {
        var point = Feature("""{"type":"Point","coordinates":[16.37,48.21]}""", srs: null);

        var error = await Assert.ThrowsAsync<PipeException>(() => GeometryAsync(new { operation = "reproject", targetSrs = 31256 }, point));
        Assert.Contains("Source srs", error.Message);

        var projected = Assert.Single(await GeometryAsync(new { operation = "reproject", targetSrs = 31256, sourceSrs = 4326 }, point));
        Assert.InRange(Xy(projected)[1], 330000, 350000);
    }

    [Fact]
    public async Task Reproject_refuses_a_grid_gview_does_not_find()
    {
        var error = await Assert.ThrowsAsync<PipeException>(() => GeometryAsync(new { operation = "reproject", targetSrs = 4326, sourceGrid = "missing.gsb" },
            Feature("""{"type":"Point","coordinates":[0,340000]}""")));

        Assert.Contains("missing.gsb", error.Message);
    }

    [Fact]
    public async Task Bounding_box_is_a_rectangle_a_line_or_a_point()
    {
        var box = Assert.Single(await GeometryAsync(new { operation = "boundingBox" }, Feature("""{"type":"LineString","coordinates":[[0,0],[10,5],[4,8]]}""")));
        var flat = Assert.Single(await GeometryAsync(new { operation = "boundingBox" }, Feature("""{"type":"LineString","coordinates":[[0,0],[10,0]]}""")));
        var point = Assert.Single(await GeometryAsync(new { operation = "boundingBox" }, Feature("""{"type":"Point","coordinates":[3,4]}""")));

        Assert.Equal("Polygon", box["geometry"]!["type"]!.GetValue<string>());
        Assert.Equal(80, GisSpatial.Geometry(box["geometry"])!.Area(), 6);
        Assert.Equal("LineString", flat["geometry"]!["type"]!.GetValue<string>());
        Assert.Equal("Point", point["geometry"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task Vertices_give_one_point_per_vertex_without_the_closing_point()
    {
        var vertices = await GeometryAsync(new { operation = "vertices", property = "v_" }, Square(0, 0, 10));

        Assert.Equal(4, vertices.Count);
        Assert.Equal(["1", "2", "3", "4"], vertices.Select(v => Property(v, "v_vertex")));
        Assert.All(vertices, v => Assert.Equal("1", Property(v, "v_part")));
        Assert.Equal([10.0, 0.0], Xy(vertices[1]));
    }

    [Fact]
    public async Task Vertex_count_leaves_out_closing_points()
    {
        var counted = Assert.Single(await GeometryAsync(new { operation = "vertexCount" }, Square(0, 0, 10)));

        Assert.Equal(4, counted["properties"]!["vertex_count"]!.GetValue<int>());
        Assert.Equal("Polygon", counted["geometry"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task Grid_cells_are_aligned_to_the_cell_size()
    {
        var cells = await GeometryAsync(new { operation = "grid", cellSize = 1000, onlyIntersecting = false },
            Feature("""{"type":"Polygon","coordinates":[[[500,0],[2500,0],[2500,900],[500,900],[500,0]]]}"""));

        Assert.Equal(3, cells.Count);
        Assert.Equal(["0/0", "0/1", "0/2"], cells.Select(c => $"{Property(c, "row")}/{Property(c, "col")}"));
        Assert.All(cells, c => Assert.Equal(1_000_000, GisSpatial.Geometry(c["geometry"])!.Area(), 3));
    }

    [Fact]
    public async Task Grid_keeps_only_the_cells_the_geometry_touches()
    {
        // a triangle from the lower left to the lower right and the upper left of 3 x 3 cells: the upper right cell stays out
        var triangle = Feature("""{"type":"Polygon","coordinates":[[[0,0],[2900,0],[0,2900],[0,0]]]}""");

        var all = await GeometryAsync(new { operation = "grid", cellSize = 1000, onlyIntersecting = false }, triangle);
        var touched = await GeometryAsync(new { operation = "grid", cellSize = 1000 }, triangle);

        Assert.Equal(9, all.Count);
        Assert.Equal(6, touched.Count);
    }

    [Fact]
    public async Task Hexagon_grid_covers_the_geometry()
    {
        var cells = await GeometryAsync(new { operation = "grid", cellSize = 100, gridShape = "hexagon" }, Square(0, 0, 300));

        Assert.True(cells.Count >= 9);
        Assert.All(cells, c => Assert.Equal(7, c["geometry"]!["coordinates"]![0]!.AsArray().Count));
        var area = 100 * 100 * Math.Sqrt(3) / 2;   // a hexagon of width 100
        Assert.All(cells, c => Assert.Equal(area, GisSpatial.Geometry(c["geometry"])!.Area(), 3));
    }

    [Fact]
    public async Task Grid_stops_at_max_cells_and_refuses_degrees()
    {
        var tooMany = await Assert.ThrowsAsync<PipeException>(() => GeometryAsync(new { operation = "grid", cellSize = 1, maxCells = 100 }, Square(0, 0, 1000)));
        var degrees = await Assert.ThrowsAsync<PipeException>(() => GeometryAsync(new { operation = "grid", cellSize = 1 }, Square(16, 48, 1, srs: 4326)));

        Assert.Contains("Max cells", tooMany.Message);
        Assert.Contains("EPSG:4326", degrees.Message);
    }

    #endregion

    #region Geometry Fields

    [Fact]
    public async Task Points_from_x_and_y_turn_rows_into_features()
    {
        var features = await FieldsAsync(new { operation = "pointFromXY", xField = "lon", yField = "lat", srs = 4326, removeSourceFields = true },
            new JsonObject { ["name"] = "Stephansdom", ["lon"] = 16.3725, ["lat"] = "48.2084" },
            new JsonObject { ["name"] = "Schloss Eggenberg", ["lon"] = "15,3911", ["lat"] = "47,0738" },
            new JsonObject { ["name"] = "Unknown", ["lon"] = "", ["lat"] = null });

        Assert.Equal([16.3725, 48.2084], Xy(features[0]));
        Assert.Equal([15.3911, 47.0738], Xy(features[1]));
        Assert.Null(features[2]["geometry"]);
        Assert.All(features, f => Assert.Equal(4326, f["srs"]!.GetValue<int>()));
        Assert.Equal("Stephansdom", Property(features[0], "name"));
        Assert.False(features[0]["properties"]!.AsObject().ContainsKey("lon"));
    }

    [Fact]
    public async Task A_coordinate_that_is_no_number_fails_with_value_and_row()
    {
        var error = await Assert.ThrowsAsync<PipeException>(() => FieldsAsync(new { operation = "pointFromXY" },
            new JsonObject { ["x"] = 1, ["y"] = 2 }, new JsonObject { ["x"] = "east", ["y"] = 2 }));

        Assert.Contains("Item 2", error.Message);
        Assert.Contains("'east'", error.Message);
    }

    [Fact]
    public async Task Failed_items_go_to_the_error_output_when_the_node_says_so()
    {
        var context = new FakeNodeContext(new { operation = "fromWkt" }, [new JsonObject { ["wkt"] = "POINT (1 2)" }, new JsonObject { ["wkt"] = "POINT (1" }], _credentials)
        {
            ErrorMode = PipeNodeErrorMode.ErrorOutput
        };
        var result = await new GeometryFieldsNode().ExecuteAsync(context, CancellationToken.None);

        Assert.Single(result.Outputs[PipePorts.Main]);
        Assert.Contains("no WKT", Assert.Single(result.Outputs[PipePorts.Error]).Json["error"]!["message"]!.GetValue<string>());
    }

    [Fact]
    public async Task Wkt_and_wkb_with_an_srid_set_the_srs()
    {
        var fromWkt = Assert.Single(await FieldsAsync(new { operation = "fromWkt", field = "shape", srs = 4326 },
            new JsonObject { ["shape"] = "SRID=31256;LINESTRING (0 0, 10 10)" }));

        // EWKB: little endian, point with the SRID flag, SRID 31256, x 1, y 2
        var ewkb = "0101000020" + Convert.ToHexString(BitConverter.GetBytes(31256)) + Convert.ToHexString(BitConverter.GetBytes(1.0)) + Convert.ToHexString(BitConverter.GetBytes(2.0));
        var fromWkb = Assert.Single(await FieldsAsync(new { operation = "fromWkb" }, new JsonObject { ["wkb"] = ewkb }));
        var plainWkb = Assert.Single(await FieldsAsync(new { operation = "fromWkb", srs = 3857 },
            new JsonObject { ["wkb"] = Convert.ToBase64String(Convert.FromHexString("0101000000" + Convert.ToHexString(BitConverter.GetBytes(3.0)) + Convert.ToHexString(BitConverter.GetBytes(4.0)))) }));

        Assert.Equal("LineString", fromWkt["geometry"]!["type"]!.GetValue<string>());
        Assert.Equal(31256, fromWkt["srs"]!.GetValue<int>());
        Assert.Equal([1.0, 2.0], Xy(fromWkb));
        Assert.Equal(31256, fromWkb["srs"]!.GetValue<int>());
        Assert.Equal([3.0, 4.0], Xy(plainWkb));
        Assert.Equal(3857, plainWkb["srs"]!.GetValue<int>());
    }

    [Fact]
    public async Task To_wkt_and_x_y_flatten_features_into_rows()
    {
        var line = Feature("""{"type":"LineString","coordinates":[[0,0],[10,10]]}""", """{"name":"L1"}""");
        var point = Feature("""{"type":"Point","coordinates":[3,4]}""", """{"name":"P1"}""");

        var wkt = Assert.Single(await FieldsAsync(new { operation = "toWkt" }, line));
        var xy = Assert.Single(await FieldsAsync(new { operation = "toXY", keepGeometry = true }, point));
        var feature = Assert.Single(await FieldsAsync(new { operation = "toWkb", flatten = false }, point));
        var error = await Assert.ThrowsAsync<PipeException>(() => FieldsAsync(new { operation = "toXY" }, line));

        Assert.Equal("L1", wkt["name"]!.GetValue<string>());
        Assert.StartsWith("LINESTRING", wkt["wkt"]!.GetValue<string>());
        Assert.False(wkt.ContainsKey("geometry"));
        Assert.Equal(3, xy["x"]!.GetValue<double>());
        Assert.Equal(4, xy["y"]!.GetValue<double>());
        Assert.Equal("Point", xy["geometry"]!["type"]!.GetValue<string>());
        Assert.StartsWith("0101000000", Property(feature, "wkb"));
        Assert.Null(feature["geometry"]);
        Assert.Contains("Centroid", error.Message);
    }

    [Fact]
    public async Task On_record_sets_rows_become_features_and_back()
    {
        var rows = await SetAsync(new JsonObject { ["name"] = "A", ["x"] = 1, ["y"] = 2 }, new JsonObject { ["name"] = "B", ["x"] = 3, ["y"] = 4 });

        var features = Assert.Single(await FakeNodeContext.RunItemsAsync(new GeometryFieldsNode(), new { operation = "pointFromXY", srs = 31256 }, _credentials, _store, rows));
        Assert.Equal(31256, features.Json["srs"]!.GetValue<int>());
        var records = await RecordsAsync(features);
        Assert.All(records, r => Assert.Equal(["geometry"], r.Binary));
        Assert.Equal("B", records[1].Json["properties"]!["name"]!.GetValue<string>());

        var back = Assert.Single(await FakeNodeContext.RunItemsAsync(new GeometryFieldsNode(), new { operation = "toWkt" }, _credentials, _store, features));
        var flat = await RecordsAsync(back);
        Assert.Equal(["POINT (1 2)", "POINT (3 4)"], flat.Select(r => r.Json["wkt"]!.GetValue<string>().Replace("  ", " ")));
        Assert.All(flat, r => Assert.Empty(r.Binary));
    }

    #endregion

    #region Validate Geometry

    [Fact]
    public async Task Invalid_geometries_go_out_with_the_reason_and_where()
    {
        var bowtie = Feature("""{"type":"Polygon","coordinates":[[[0,0],[10,10],[10,0],[0,10],[0,0]]]}""", """{"parcel":"9/1"}""");

        var ports = await ValidateAsync(new { }, Square(0, 0, 10), bowtie);

        Assert.Single(ports[ValidateGeometryNode.ValidPort]);
        var invalid = Assert.Single(ports[ValidateGeometryNode.InvalidPort]);
        Assert.Equal("9/1", Property(invalid, "parcel"));
        Assert.StartsWith("SelfIntersection at 5 5", Property(invalid, "invalid_reason"));
        Assert.Equal("Polygon", invalid["geometry"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_missing_geometry_is_invalid_unless_allowed()
    {
        var empty = Feature("null");

        var strict = await ValidateAsync(new { }, empty);
        var lenient = await ValidateAsync(new { requireGeometry = false }, empty);

        Assert.Equal(ValidateGeometryNode.NoGeometry, Property(Assert.Single(strict[ValidateGeometryNode.InvalidPort]), "invalid_reason"));
        Assert.Single(lenient[ValidateGeometryNode.ValidPort]);
    }

    [Fact]
    public async Task Issue_points_give_one_point_per_issue()
    {
        var bowtie = Feature("""{"type":"Polygon","coordinates":[[[0,0],[10,10],[10,0],[0,10],[0,0]]]}""");

        var point = Assert.Single((await ValidateAsync(new { issuePoints = true, reasonProperty = "issue" }, bowtie))[ValidateGeometryNode.InvalidPort]);

        Assert.Equal("Point", point["geometry"]!["type"]!.GetValue<string>());
        Assert.Equal([5.0, 5.0], Xy(point));
        Assert.StartsWith("SelfIntersection", Property(point, "issue"));
    }

    [Fact]
    public async Task Duplicate_vertices_and_short_segments_are_checked_on_request()
    {
        var line = Feature("""{"type":"LineString","coordinates":[[0,0],[5,0],[5,0],[5.001,0],[10,0]]}""");

        var lenient = await ValidateAsync(new { }, line);
        var strict = await ValidateAsync(new { duplicateVertices = true, minSegmentLength = 0.01 }, line);

        Assert.Single(lenient[ValidateGeometryNode.ValidPort]);
        var reason = Property(Assert.Single(strict[ValidateGeometryNode.InvalidPort]), "invalid_reason");
        Assert.Contains("DuplicateVertex at 5 0", reason);
        Assert.Contains("ShortSegment at 5.001 0", reason);
    }

    [Fact]
    public async Task On_record_sets_both_outputs_are_sets()
    {
        var items = new[]
        {
            Square(0, 0, 10),
            Feature("""{"type":"Polygon","coordinates":[[[0,0],[10,10],[10,0],[0,10],[0,0]]]}""")
        }.Select(j => new PipeItem(j)).ToArray();
        var set = Assert.Single(await FakeNodeContext.RunItemsAsync(new FeatureSetNode(), new { operation = "fromItems" }, _credentials, _store, items));

        var ports = await FakeNodeContext.RunItemsAsync(new ValidateGeometryNode(), new { }, _credentials, _store,
            new Dictionary<string, IReadOnlyList<PipeItem>> { [PipePorts.Main] = [set] });

        Assert.Equal(1, Assert.Single(ports[ValidateGeometryNode.ValidPort]).Json["count"]!.GetValue<long>());
        var invalid = await RecordsAsync(Assert.Single(ports[ValidateGeometryNode.InvalidPort]));
        Assert.StartsWith("SelfIntersection", Assert.Single(invalid).Json["properties"]!["invalid_reason"]!.GetValue<string>());
    }

    #endregion
}

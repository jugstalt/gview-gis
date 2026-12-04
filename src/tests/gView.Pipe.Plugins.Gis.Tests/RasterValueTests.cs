using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Path = System.IO.Path;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>Raster Value (ADR 0015) on small ASCII grids written here: RasterNet reads them, but writes no GeoTIFF.</summary>
public sealed class RasterValueTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gview-pipe-gis-tests", Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, object> _credentials = new();

    public RasterValueTests()
    {
        Directory.CreateDirectory(_folder);
        new GisPluginStartup().ConfigureServices(new Microsoft.Extensions.DependencyInjection.ServiceCollection());

        // a slope: the value of a cell is its column, so between the cell centres it is x - 0.5; one cell has no data
        var slope = Grid("slope.asc", 10, 10, 0, 0, 1, (c, r) => c == 5 && r == 5 ? -9999 : c);
        _credentials["slope"] = new GisRasterCredential { Path = slope };

        // land cover: 1 on the left half, 2 on the right, the top-left cell without data
        var classes = Grid("classes.asc", 4, 4, 0, 0, 1, (c, r) => c == 0 && r == 0 ? -9999 : c < 2 ? 1 : 2);
        _credentials["classes"] = new GisRasterCredential { Path = classes };
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException) { }
    }

    /// <summary>An ASCII grid; <paramref name="value"/> gets column and row from the top.</summary>
    private string Grid(string name, int columns, int rows, double x, double y, double cellSize, Func<int, int, double> value, string? folder = null)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"ncols {columns}\nnrows {rows}\nxllcorner {x}\nyllcorner {y}\ncellsize {cellSize}\nNODATA_value -9999\n");
        for (var r = 0; r < rows; r++)
        {
            text.AppendLine(string.Join(" ", Enumerable.Range(0, columns).Select(c => value(c, r).ToString(CultureInfo.InvariantCulture))));
        }
        var path = Path.Combine(folder ?? _folder, name);
        File.WriteAllText(path, text.ToString());
        return path;
    }

    static private JsonObject Feature(string geometry, int? srs = 31256, string properties = "{}")
        => new()
        {
            ["type"] = "Feature",
            ["geometry"] = JsonNode.Parse(geometry),
            ["properties"] = JsonNode.Parse(properties),
            ["srs"] = srs
        };

    static private JsonObject Point(double x, double y, int? srs = 31256)
        => Feature(FormattableString.Invariant($$"""{"type":"Point","coordinates":[{{x}},{{y}}]}"""), srs);

    private Task<List<JsonObject>> RunAsync(object parameters, params JsonObject[] input)
        => FakeNodeContext.RunAsync(new RasterValueNode(), parameters, _credentials, input);

    static private double? Number(JsonNode? node) => node?.GetValue<double>();

    static private double? Value(JsonObject item, string property = "value") => Number(item["properties"]![property]);

    [Fact]
    public async Task Value_at_point_is_bilinear_between_the_cell_centres_or_the_nearest_cell()
    {
        var bilinear = await RunAsync(new { credentialId = "slope" }, Point(3, 7), Point(2.25, 1));
        Assert.Equal(2.5, Value(bilinear[0]));
        Assert.Equal(1.75, Value(bilinear[1])!.Value, 9);

        var nearest = await RunAsync(new { credentialId = "slope", interpolation = "nearest", property = "height" }, Point(3, 7), Point(2.25, 1));
        Assert.Equal(3, Value(nearest[0], "height"));
        Assert.Equal(2, Value(nearest[1], "height"));
    }

    [Fact]
    public async Task At_the_edge_only_cells_of_the_raster_count()
    {
        var result = Assert.Single(await RunAsync(new { credentialId = "slope" }, Point(0.2, 5.5)));
        Assert.Equal(0, Value(result));
    }

    [Fact]
    public async Task No_data_and_points_outside_are_null_and_the_item_stays()
    {
        // the cell at column 5, row 5 from the top is [5, 6) x [4, 5)
        var result = await RunAsync(new { credentialId = "slope" }, Point(5.5, 4.5), Point(20, 5), Point(4.6, 4.5));

        Assert.Equal(3, result.Count);
        Assert.Null(result[0]["properties"]!["value"]);
        Assert.True(result[0]["properties"]!.AsObject().ContainsKey("value"));
        Assert.Null(result[1]["properties"]!["value"]);
        // a neighbour without data leaves the weights of the others
        Assert.Equal(4, Value(result[2]));
    }

    [Fact]
    public async Task A_multipoint_gets_an_array_and_a_polygon_the_value_at_its_point_on_surface()
    {
        var result = await RunAsync(new { credentialId = "slope" },
            Feature("""{"type":"MultiPoint","coordinates":[[3,7],[30,7]]}"""),
            Feature("""{"type":"Polygon","coordinates":[[[2,2],[4,2],[4,4],[2,4],[2,2]]]}"""));

        var values = Assert.IsType<JsonArray>(result[0]["properties"]!["value"]);
        Assert.Equal(2, values.Count);
        Assert.Equal(2.5, Number(values[0]));
        Assert.Null(values[1]);
        Assert.InRange(Value(result[1])!.Value, 1.5, 3.5);
    }

    [Fact]
    public async Task Line_profile_gives_the_figures_of_the_samples()
    {
        // up from 0 to 4, then back to 2
        var line = Feature("""{"type":"LineString","coordinates":[[0.5,7],[4.5,7],[2.5,7]]}""");
        var result = Assert.Single(await RunAsync(new { credentialId = "slope", operation = "lineProfile", property = "height", step = 1, profile = "array" }, line));

        var height = result["properties"]!["height"]!;
        Assert.Equal(0, Number(height["min"]));
        Assert.Equal(4, Number(height["max"]));
        Assert.Equal(0, Number(height["start"]));
        Assert.Equal(2, Number(height["end"]));
        Assert.Equal(4, Number(height["ascent"]));
        Assert.Equal(2, Number(height["descent"]));
        Assert.Equal(15.0 / 7, Number(height["mean"])!.Value, 9);

        var profile = height["profile"]!.AsArray();
        Assert.Equal([0, 1, 2, 3, 4, 5, 6], profile.Select(p => Number(p![0])!.Value));
        Assert.Equal([0, 1, 2, 3, 4, 3, 2], profile.Select(p => Number(p![1])!.Value));
    }

    [Fact]
    public async Task Line_profile_samples_the_vertices_between_the_steps()
    {
        var line = Feature("""{"type":"LineString","coordinates":[[0.5,7],[4.5,7],[6.5,7]]}""");
        var result = Assert.Single(await RunAsync(new { credentialId = "slope", operation = "lineProfile", step = 1.5, profile = "array" }, line));

        var distances = result["properties"]!["value"]!["profile"]!.AsArray().Select(p => Number(p![0])!.Value);
        Assert.Equal([0, 1.5, 3, 4, 4.5, 6], distances);
    }

    [Fact]
    public async Task Line_profile_as_items_gives_one_point_per_sample()
    {
        var line = Feature("""{"type":"LineString","coordinates":[[0.5,7],[3.5,7]]}""", properties: """{"pipe":"W-1"}""");
        var result = await RunAsync(new { credentialId = "slope", operation = "lineProfile", property = "height", profile = "items" }, line);

        // the default step is the cell size
        Assert.Equal(4, result.Count);
        Assert.All(result, r => Assert.Equal("Point", r["geometry"]!["type"]!.GetValue<string>()));
        Assert.All(result, r => Assert.Equal("W-1", r["properties"]!["pipe"]!.GetValue<string>()));
        Assert.Equal([0, 1, 2, 3], result.Select(r => Number(r["properties"]!["distance"])!.Value));
        Assert.Equal([0, 1, 2, 3], result.Select(r => Value(r, "height")!.Value));
        Assert.Equal(2.5, result[2]["geometry"]!["coordinates"]![0]!.GetValue<double>());
    }

    [Fact]
    public async Task Line_profile_needs_a_projected_srs()
    {
        var line = Feature("""{"type":"LineString","coordinates":[[0.5,7],[3.5,7]]}""", srs: 4326);
        var error = await Assert.ThrowsAsync<PipeException>(() => RunAsync(new { credentialId = "slope", operation = "lineProfile" }, line));
        Assert.Contains("projected", error.Message);
    }

    [Fact]
    public async Task Zonal_statistics_count_the_cells_whose_centre_lies_inside()
    {
        var all = Feature("""{"type":"Polygon","coordinates":[[[0,0],[4,0],[4,4],[0,4],[0,0]]]}""");
        // a hole of four cells in the middle
        var ring = Feature("""{"type":"Polygon","coordinates":[[[0,0],[4,0],[4,4],[0,4],[0,0]],[[1,1],[3,1],[3,3],[1,3],[1,1]]]}""");
        var result = await RunAsync(new { credentialId = "classes", operation = "zonalStatistics", property = "cover", classes = true }, all, ring);

        var cover = result[0]["properties"]!["cover"]!;
        Assert.Equal(15, cover["count"]!.GetValue<long>());
        Assert.Equal(1, cover["nodata"]!.GetValue<long>());
        Assert.Equal(1, Number(cover["min"]));
        Assert.Equal(2, Number(cover["max"]));
        Assert.Equal(23, Number(cover["sum"]));
        Assert.Equal(7, cover["classes"]!["1"]!["count"]!.GetValue<long>());
        Assert.Equal(8.0 / 15, Number(cover["classes"]!["2"]!["share"])!.Value, 9);

        var holed = result[1]["properties"]!["cover"]!;
        Assert.Equal(11, holed["count"]!.GetValue<long>());
        Assert.Equal(1, holed["nodata"]!.GetValue<long>());
    }

    [Fact]
    public async Task Zonal_statistics_fail_above_max_cells_before_reading()
    {
        var all = Feature("""{"type":"Polygon","coordinates":[[[0,0],[4,0],[4,4],[0,4],[0,0]]]}""");
        var error = await Assert.ThrowsAsync<PipeException>(() => RunAsync(new { credentialId = "classes", operation = "zonalStatistics", maxCells = 10 }, all));
        Assert.Contains("Max cells", error.Message);
    }

    [Fact]
    public async Task A_folder_of_tiles_is_one_raster_and_seams_take_cells_of_the_neighbour()
    {
        var tiles = Path.Combine(_folder, "tiles");
        Directory.CreateDirectory(Path.Combine(tiles, "east"));
        Grid("west.asc", 5, 10, 0, 0, 1, (c, r) => c, tiles);
        var east = Grid("east.asc", 5, 10, 5, 0, 1, (c, r) => 5 + c, Path.Combine(tiles, "east"));
        // another cell size: left out with a warning
        Grid("coarse.asc", 2, 2, 20, 0, 2, (c, r) => 99, tiles);
        _credentials["tiles"] = new GisRasterCredential { Path = tiles, Pattern = "*.asc" };

        var result = await RunAsync(new { credentialId = "tiles" }, Point(5, 5), Point(7.2, 5), Point(21, 1));
        Assert.Equal(4.5, Value(result[0]));
        Assert.Equal(6.7, Value(result[1])!.Value, 9);
        Assert.Null(Value(result[2]));

        var profile = Assert.Single(await RunAsync(new { credentialId = "tiles", operation = "lineProfile", step = 1 },
            Feature("""{"type":"LineString","coordinates":[[0.5,5],[9.5,5]]}""")));
        Assert.Equal(9, Number(profile["properties"]!["value"]!["ascent"]));

        // a changed tile is read again
        Grid("east.asc", 5, 10, 5, 0, 1, (c, r) => 100 + c, Path.Combine(tiles, "east"));
        File.SetLastWriteTimeUtc(east, DateTime.UtcNow.AddMinutes(1));
        var renewed = Assert.Single(await RunAsync(new { credentialId = "tiles", interpolation = "nearest" }, Point(7.2, 5)));
        Assert.Equal(102, Value(renewed));
    }

    [Fact]
    public async Task Items_in_another_srs_are_projected_into_that_of_the_raster()
    {
        // Web Mercator around 1° east on the equator: x = 111319.49
        var mercator = Grid("mercator.asc", 10, 10, 111000, -500, 100, (c, r) => c);
        _credentials["mercator"] = new GisRasterCredential { Path = mercator, Srs = 3857 };

        var result = Assert.Single(await RunAsync(new { credentialId = "mercator", interpolation = "nearest" }, Point(1, 0, srs: 4326)));
        Assert.Equal(3, Value(result));
        Assert.Equal(4326, result["srs"]!.GetValue<int>());
        Assert.Equal(1, result["geometry"]!["coordinates"]![0]!.GetValue<double>());
    }

    [Fact]
    public async Task A_file_attached_to_the_item_is_the_raster()
    {
        var store = new TestBinaryStore();
        var path = Grid("upload.asc", 4, 4, 0, 0, 1, (c, r) => 10 * c);
        await using var content = File.OpenRead(path);
        var item = new PipeItem(Point(2.5, 2.5));
        item.Binary["dem"] = await store.StoreAsync(content, "upload.asc", "text/plain");

        var result = Assert.Single(await FakeNodeContext.RunItemsAsync(new RasterValueNode(),
            new { source = "file", attachment = "dem", interpolation = "nearest" }, _credentials, store, item));
        Assert.Equal(20, Value(result.Json));
    }

    [Fact]
    public async Task Record_sets_are_processed_feature_by_feature()
    {
        var store = new TestBinaryStore();
        var set = Assert.Single(await FakeNodeContext.RunItemsAsync(new FeatureSetNode(), new { operation = "fromItems" }, _credentials, store,
            new PipeItem(Point(3, 7)), new PipeItem(Point(20, 7))));
        var values = Assert.Single(await FakeNodeContext.RunItemsAsync(new RasterValueNode(), new { credentialId = "slope", property = "height" }, _credentials, store, set));
        var items = await FakeNodeContext.RunItemsAsync(new FeatureSetNode(), new { operation = "toItems" }, _credentials, store, values);

        Assert.Equal(2, items.Count);
        Assert.Equal(2.5, Value(items[0].Json, "height"));
        Assert.Null(Value(items[1].Json, "height"));
        Assert.Equal("Point", items[0].Json["geometry"]!["type"]!.GetValue<string>());
    }

    [Fact]
    public void Samples_lie_on_the_steps_and_the_vertices()
    {
        var line = (SpatialNET.IPolyline2D)GisSpatial.Geometry(JsonNode.Parse("""{"type":"LineString","coordinates":[[0,0],[2.5,0],[2.5,2]]}"""))!;
        var samples = RasterValueNode.Samples(line, 1);
        Assert.Equal([0, 1, 2, 2.5, 3, 4, 4.5], samples.Select(s => s.Distance));
        Assert.Equal(2.5, samples[4].Coordinate.X);
        Assert.Equal(0.5, samples[4].Coordinate.Y, 9);
    }
}

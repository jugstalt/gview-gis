using gView.DataSources.Fdb.SQLite;
using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using gView.Framework.Geometry;
using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Plugins.Gis.FeatureSets;
using SpatialNET;
using System.Text.Json.Nodes;
using Path = System.IO.Path;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>Record sets of the GIS nodes (gView ADR 0006, gview-pipe ADR 0049): read on demand, cached, processed and written feature by feature.</summary>
public sealed class FeatureSetTests : IAsyncLifetime
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gview-pipe-gis-tests", Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, object> _credentials = new();
    private readonly TestBinaryStore _store = new();

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        new GisPluginStartup().ConfigureServices(new Microsoft.Extensions.DependencyInjection.ServiceCollection());

        var file = Path.Combine(_folder, "cadastre.fdb");
        var database = new SQLiteFDB();
        Assert.True(database.Create(file), database.LastErrorMessage);
        Assert.True(await database.Open(file), database.LastErrorMessage);
        Assert.True(await database.CreateDataset("cadastre", null!) >= 0, database.LastErrorMessage);
        foreach (var name in new[] { "parcels", "copy" })
        {
            var fields = new FieldCollection();
            fields.Add(new Field("parcel", FieldType.String, 20));
            fields.Add(new Field("landuse", FieldType.String, 20));
            fields.Add(new Field("value", FieldType.integer));
            Assert.True(await database.CreateFeatureClass("cadastre", name, new GeometryDef(GeometryType.Polygon), fields) >= 0, database.LastErrorMessage);
        }
        database.Dispose();

        _credentials["cadastre"] = new GisDatasourceCredential { Type = GisDatasourceType.FdbSqlite, ConnectionString = $"Data Source={file};dsname=cadastre" };

        // a row of squares 10 x 10: the first three are meadow, the other two forest
        await FakeNodeContext.RunAsync(new WriteFeaturesNode(), new { credentialId = "cadastre", featureClass = "parcels", mode = "insert" }, _credentials,
            Square("1/1", "meadow", 0, 100), Square("1/2", "meadow", 10, 200), Square("1/3", "meadow", 20, 300),
            Square("2/1", "forest", 30, 400), Square("2/2", "forest", 40, 500));
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return Task.CompletedTask;
    }

    static private JsonObject Square(string parcel, string landuse, double x, int value)
        => new()
        {
            ["type"] = "Feature",
            ["geometry"] = new JsonObject
            {
                ["type"] = "Polygon",
                ["coordinates"] = new JsonArray(new JsonArray(
                    new JsonArray(x, 0), new JsonArray(x + 10, 0), new JsonArray(x + 10, 10), new JsonArray(x, 10), new JsonArray(x, 0)))
            },
            ["properties"] = new JsonObject { ["parcel"] = parcel, ["landuse"] = landuse, ["value"] = value }
        };

    private async Task<PipeItem> ReadSetAsync(string featureClass = "parcels")
    {
        var output = await FakeNodeContext.RunItemsAsync(new ReadFeaturesNode(), new { credentialId = "cadastre", featureClass, output = "recordSetOnDemand" }, _credentials, _store, new PipeItem());
        return Assert.Single(output);
    }

    private async Task<List<JsonObject>> ToItemsAsync(PipeItem set)
        => (await FakeNodeContext.RunItemsAsync(new FeatureSetNode(), new { operation = "toItems" }, _credentials, _store, set)).Select(i => i.Json).ToList();

    static private double Area(JsonObject feature) => GisSpatial.Geometry(feature["geometry"])!.Area();

    static private string Text(JsonObject feature, string property) => feature["properties"]![property]!.ToString();

    [Fact]
    public async Task Read_features_as_set_gives_one_item_that_reads_the_features_on_demand()
    {
        var set = await ReadSetAsync();

        Assert.Equal("RecordSet", set.Json["type"]!.GetValue<string>());
        Assert.Equal("query", set.Json["source"]!.GetValue<string>());
        Assert.Equal("parcels", set.Json["featureClass"]!.GetValue<string>());
        Assert.Empty(set.Binary);

        var features = await ToItemsAsync(set);
        Assert.Equal(["1/1", "1/2", "1/3", "2/1", "2/2"], features.Select(f => Text(f, "parcel")).Order());
        Assert.All(features, f => Assert.Equal(100, Area(f), 6));
        Assert.All(features, f => Assert.True(f["id"]!.GetValue<int>() > 0));
    }

    [Fact]
    public async Task Cache_keeps_the_features_in_a_file_set()
    {
        foreach (var keepIn in new[] { "memory", "tempFolder" })
        {
            var cached = Assert.Single(await FakeNodeContext.RunItemsAsync(new FeatureSetNode(), new { operation = "cache", keepIn }, _credentials, _store, await ReadSetAsync()));

            Assert.Equal("file", cached.Json["source"]!.GetValue<string>());
            Assert.Equal(5, cached.Json["count"]!.GetValue<long>());
            Assert.Equal("[0,0,50,10]", cached.Json["bbox"]!.ToJsonString());
            Assert.True(cached.Binary.ContainsKey("records"));
            Assert.Equal(5, (await ToItemsAsync(cached)).Count);
        }
    }

    [Fact]
    public async Task From_items_and_to_items_round_trip()
    {
        var items = new[] { Square("9/1", "garden", 0, 7), Square("9/2", "garden", 10, 8) }.Select(j => new PipeItem(j)).ToArray();
        var set = Assert.Single(await FakeNodeContext.RunItemsAsync(new FeatureSetNode(), new { operation = "fromItems" }, _credentials, _store, items));

        var back = await ToItemsAsync(set);

        Assert.Equal(["9/1", "9/2"], back.Select(f => Text(f, "parcel")));
        Assert.Equal(7, back[0]["properties"]!["value"]!.GetValue<long>());
        Assert.Equal(100, Area(back[1]), 6);
    }

    [Fact]
    public async Task Dissolve_of_a_set_equals_that_of_items()
    {
        var parameters = new { operation = "dissolve", groupBy = new[] { "landuse" }, aggregates = new Dictionary<string, string> { ["parcels"] = "count", ["total"] = "sum(value)", ["first"] = "min(parcel)" } };
        var fromItems = await FakeNodeContext.RunAsync(new SpatialAggregateNode(), parameters, _credentials,
            (await ToItemsAsync(await ReadSetAsync())).ToArray());

        // a query set is sorted by the data source and dissolved group by group, a cached one by groups in memory
        var querySet = await ReadSetAsync();
        var cachedSet = Assert.Single(await FakeNodeContext.RunItemsAsync(new FeatureSetNode(), new { operation = "cache" }, _credentials, _store, querySet));
        foreach (var set in new[] { querySet, cachedSet })
        {
            var result = Assert.Single(await FakeNodeContext.RunItemsAsync(new SpatialAggregateNode(), parameters, _credentials, _store, set));
            Assert.Equal("RecordSet", result.Json["type"]!.GetValue<string>());
            var fromSet = await ToItemsAsync(result);

            Assert.Equal(fromItems.Select(f => Text(f, "landuse")).Order(), fromSet.Select(f => Text(f, "landuse")).Order());
            foreach (var group in fromSet)
            {
                var expected = fromItems.Single(f => Text(f, "landuse") == Text(group, "landuse"));
                Assert.Equal(Area(expected), Area(group), 6);
                Assert.Equal(expected["properties"]!["parcels"]!.GetValue<int>(), group["properties"]!["parcels"]!.GetValue<long>());
                Assert.Equal(expected["properties"]!["total"]!.GetValue<double>(), group["properties"]!["total"]!.GetValue<double>());
                Assert.Equal("Polygon", group["geometry"]!["type"]!.GetValue<string>());   // the squares merged into one
            }
        }
    }

    [Fact]
    public async Task Dissolve_without_group_merges_everything()
    {
        var result = Assert.Single(await FakeNodeContext.RunItemsAsync(new SpatialAggregateNode(), new { operation = "dissolve" }, _credentials, _store, await ReadSetAsync()));
        var merged = Assert.Single(await ToItemsAsync(result));

        Assert.Equal(500, Area(merged), 6);
    }

    [Fact]
    public void Dissolve_aggregates_values_feature_by_feature()
    {
        var dissolve = new GisDissolve(["landuse"], [("n", "count", null), ("total", "sum", "value"), ("all", "list", "value"), ("low", "min", "value")], null);
        var square = GisFeature.ToWkb(GisSpatial.Geometry(Square("x", "x", 0, 0)["geometry"]));
        dissolve.Add(new JsonObject { ["landuse"] = "a", ["value"] = JsonValue.Create(400L) }, 1, square);
        dissolve.Add(new JsonObject { ["landuse"] = "a", ["value"] = 500 }, 2, square);

        var result = Assert.Single(dissolve.Finish());

        Assert.Equal("""{"landuse":"a","n":2,"total":900,"all":[400,500],"low":400}""", result.Properties.ToJsonString());
    }

    [Fact]
    public async Task Progress_counts_the_features_and_tells_the_share_once_counted()
    {
        var context = new FakeNodeContext(new { }, new Dictionary<string, IReadOnlyList<JsonObject>>(), _credentials) { BinaryStore = _store };
        var progress = new GisProgress(context, "dissolved") { Detail = () => "2 group(s)" };
        for (var i = 0; i < 3; i++)
        {
            progress.Step();
        }
        Assert.StartsWith("3 features dissolved", progress.Text);

        progress.Total = await GisFeatureSets.CountAsync(context, [await ReadSetAsync()], CancellationToken.None);
        progress.Phase("Uniting the last group");

        Assert.Equal(5, progress.Total);
        Assert.Matches(@"^3 of 5 \(60 %\) features dissolved, .*/s, 2 group\(s\) - Uniting the last group$", progress.Text);
        // the node in the editor gets the numbers and, as text, the detail and the phase
        Assert.Equal(new PipeNodeProgress(3, 5, "2 group(s) · Uniting the last group"), context.Reports[^1]);
    }

    [Fact]
    public void Sorted_dissolve_notices_a_group_that_comes_again()
    {
        var dissolve = new GisDissolve(["landuse"], [], null);
        dissolve.AddSorted(new JsonObject { ["landuse"] = "a" }, 1, null);
        dissolve.AddSorted(new JsonObject { ["landuse"] = "b" }, 2, null);

        Assert.Throws<GisDissolve.OutOfOrderException>(() => dissolve.AddSorted(new JsonObject { ["landuse"] = "a" }, 3, null));
    }

    [Fact]
    public async Task Many_geometries_are_united_in_blocks()
    {
        var dissolve = new GisDissolve([], [("n", "count", null)], 31256);
        var factory = GisSpatial.Factory;
        // 2,500 squares side by side: more than two blocks
        for (var i = 0; i < 2500; i++)
        {
            var square = GisFeature.ToWkb(GisSpatial.Geometry(Square("x", "x", i * 10, 0)["geometry"]));
            dissolve.Add(new JsonObject(), i, square);
        }

        var result = Assert.Single(dissolve.Finish());

        Assert.Equal(2500, result.Properties["n"]!.GetValue<long>());
        Assert.Equal(250_000, result.Geometry()!.Area(), 3);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Geometry_on_a_set_works_feature_by_feature()
    {
        var result = Assert.Single(await FakeNodeContext.RunItemsAsync(new GeometryNode(), new { operation = "area", property = "area_m2" }, _credentials, _store, await ReadSetAsync()));

        var features = await ToItemsAsync(result);

        Assert.Equal(5, features.Count);
        Assert.All(features, f => Assert.Equal(100, f["properties"]!["area_m2"]!.GetValue<double>(), 6));
    }

    [Fact]
    public async Task Spatial_join_streams_the_main_set()
    {
        var overlay = new PipeItem(Square("district", "x", 5, 0));
        overlay.Json["properties"] = new JsonObject { ["district"] = "north" };
        var outputs = await FakeNodeContext.RunItemsAsync(new SpatialJoinNode(), new { operation = "join", unmatched = "drop" }, _credentials, _store,
            new Dictionary<string, IReadOnlyList<PipeItem>> { [PipePorts.Main] = [await ReadSetAsync()], [SpatialJoinNode.OverlayPort] = [overlay] });

        var joined = await ToItemsAsync(Assert.Single(outputs[PipePorts.Main]));

        // the district covers 5..15: parcels 1/1 and 1/2 overlap it
        Assert.Equal(["1/1", "1/2"], joined.Select(f => Text(f, "parcel")).Order());
        Assert.All(joined, f => Assert.Equal("north", Text(f, "join_district")));
    }

    [Fact]
    public async Task Spatial_join_writes_the_unmatched_features_of_a_set_into_a_set_of_their_own()
    {
        var overlay = new PipeItem(Square("district", "x", 10, 0));
        var outputs = await FakeNodeContext.RunItemsAsync(new SpatialJoinNode(), new { operation = "join", relation = "touches", unmatched = "output" }, _credentials, _store,
            new Dictionary<string, IReadOnlyList<PipeItem>> { [PipePorts.Main] = [await ReadSetAsync()], [SpatialJoinNode.OverlayPort] = [overlay] });

        var touching = await ToItemsAsync(Assert.Single(outputs[PipePorts.Main]));
        var unmatched = await ToItemsAsync(Assert.Single(outputs[SpatialJoinNode.UnmatchedPort]));

        // the district is parcel 1/2 itself: 1/1 and 1/3 touch it, 1/2 equals it
        Assert.Equal(["1/1", "1/3"], touching.Select(f => Text(f, "parcel")).Order());
        Assert.Equal(["1/2", "2/1", "2/2"], unmatched.Select(f => Text(f, "parcel")).Order());
    }

    [Fact]
    public async Task Snap_together_and_node_lines_work_on_a_set()
    {
        var snapped = await ToItemsAsync(Assert.Single(await FakeNodeContext.RunItemsAsync(new SpatialAggregateNode(),
            new { operation = "snapTogether", tolerance = 0.05 }, _credentials, _store, await ReadSetAsync())));
        var noded = await ToItemsAsync(Assert.Single(await FakeNodeContext.RunItemsAsync(new SpatialAggregateNode(),
            new { operation = "nodeLines" }, _credentials, _store, await ReadSetAsync())));

        Assert.Equal(5, snapped.Count);
        Assert.Equal(["1/1", "1/2", "1/3", "2/1", "2/2"], noded.Select(f => Text(f, "parcel")).Order());   // polygons pass through
        Assert.All(snapped, f => Assert.Equal(100, Area(f), 6));
    }

    [Fact]
    public async Task Write_features_writes_a_set_in_chunks_and_answers_with_numbers()
    {
        var outputs = await FakeNodeContext.RunItemsAsync(new WriteFeaturesNode(), new { credentialId = "cadastre", featureClass = "copy", mode = "insert", batchSize = 2 },
            _credentials, _store, new Dictionary<string, IReadOnlyList<PipeItem>> { [PipePorts.Main] = [await ReadSetAsync()] });

        var summary = Assert.Single(outputs[PipePorts.Main]).Json;
        Assert.Equal(5, summary["written"]!.GetValue<long>());
        Assert.Equal(0, summary["failed"]!.GetValue<long>());

        var copied = await ToItemsAsync(await ReadSetAsync("copy"));
        Assert.Equal(["1/1", "1/2", "1/3", "2/1", "2/2"], copied.Select(f => Text(f, "parcel")).Order());
        Assert.All(copied, f => Assert.Equal(100, Area(f), 6));
    }

    [Fact]
    public async Task Features_of_a_set_that_fail_go_to_the_error_set()
    {
        // no parcel of the set is in copy yet: every update fails
        var outputs = await FakeNodeContext.RunItemsAsync(new WriteFeaturesNode(),
            new { credentialId = "cadastre", featureClass = "copy", mode = "update", keyField = "parcel", onError = "skipItem" },
            _credentials, _store, new Dictionary<string, IReadOnlyList<PipeItem>> { [PipePorts.Main] = [await ReadSetAsync()] });

        Assert.Equal(5, Assert.Single(outputs[PipePorts.Main]).Json["failed"]!.GetValue<long>());
        var errors = await ToItemsAsync(Assert.Single(outputs[PipePorts.Error]));
        Assert.Equal(5, errors.Count);
        Assert.All(errors, f => Assert.Contains("No feature with the key", Text(f, "error")));
        Assert.All(errors, f => Assert.Equal(100, Area(f), 6));
    }

    [Fact]
    public async Task Sets_and_items_dont_mix()
    {
        var set = await ReadSetAsync();
        var error = await Assert.ThrowsAsync<PipeException>(() => FakeNodeContext.RunItemsAsync(new GeometryNode(), new { operation = "centroid" }, _credentials, _store,
            set, new PipeItem(Square("x", "x", 0, 0))));

        Assert.Contains("mixes record sets and items", error.Message);
    }

    [Fact]
    public void A_polygon_with_a_hole_survives_wkb_both_ways()
    {
        var polygon = new Polygon();
        polygon.AddRing(new Ring(new List<IPoint> { new Point(0, 0), new Point(10, 0), new Point(10, 10), new Point(0, 10) }));
        polygon.AddRing(new Hole(new List<IPoint> { new Point(2, 2), new Point(4, 2), new Point(4, 4), new Point(2, 4) }));

        var feature = new GisFeature { Id = 7, Properties = new JsonObject { ["a"] = "ä" }, Srs = 31256, Wkb = GisFeature.ToWkb((IGeometry)polygon) };
        var record = feature.ToRecord();

        Assert.Equal("""{"type":"Feature","id":7,"properties":{"a":"ä"},"srs":31256}""", record.Json.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        Assert.Equal("wkb", record.Binary["geometry"].Type);

        var back = GisFeature.FromRecord(record);

        Assert.Equal(7, back.Id!.GetValue<int>());
        Assert.Equal("ä", back.Properties["a"]!.GetValue<string>());
        Assert.Equal(31256, back.Srs);
        Assert.Equal(96, back.Geometry()!.Area(), 6);
        var gview = Assert.IsAssignableFrom<IPolygon>(back.GViewGeometry());
        Assert.Equal(2, gview.RingCount);
        Assert.Equal(96, GisFeature.ToWkb(gview) is { } again ? new GisFeature { Wkb = again }.Geometry()!.Area() : 0, 6);
    }

    [Fact]
    public void The_wkb_converter_gives_geojson_wkt_and_the_bounding_box()
    {
        var converter = new GisWkbConverter();
        var wkb = converter.FromJson(Square("x", "x", 10, 0)["geometry"])!;

        Assert.Equal("Polygon", converter.ToJson(wkb)!["type"]!.GetValue<string>());
        Assert.StartsWith("POLYGON", converter.ToText(wkb));
        Assert.Null(converter.FromJson(null));

        var summary = converter.CreateSummary();
        summary.Add(wkb);
        summary.Add(converter.FromJson(Square("y", "y", 40, 0)["geometry"])!);
        var set = new JsonObject();
        summary.WriteTo(set);
        Assert.Equal(["bbox"], summary.Keys);
        Assert.Equal("[10,0,50,10]", set["bbox"]!.ToJsonString());
    }

    [Fact]
    public void A_flat_record_of_another_source_is_a_feature_with_its_fields_as_properties()
    {
        var set = new PipeItem(new JsonObject { ["type"] = "RecordSet", ["srs"] = 4326 });
        var record = new PipeRecord(new JsonObject { ["name"] = "A", ["amount"] = 3 }) { Set = set };
        record.Binary["shape"] = new PipeRecordBinary("wkb", new GisWkbConverter().FromJson(Square("x", "x", 0, 0)["geometry"])!);

        var feature = GisFeature.FromRecord(record);

        Assert.Null(feature.Id);
        Assert.Equal("A", feature.Properties["name"]!.GetValue<string>());
        Assert.Equal(4326, feature.Srs);
        Assert.Equal(100, feature.Geometry()!.Area(), 6);
    }

    [Fact]
    public async Task Read_features_as_record_set_reads_them_now_into_a_file_set()
    {
        var set = Assert.Single(await FakeNodeContext.RunItemsAsync(new ReadFeaturesNode(), new { credentialId = "cadastre", featureClass = "parcels", output = "recordSet" },
            _credentials, _store, new PipeItem()));

        Assert.Equal("RecordSet", set.Json["type"]!.GetValue<string>());
        Assert.Equal("file", set.Json["source"]!.GetValue<string>());
        Assert.Equal(5, set.Json["count"]!.GetValue<long>());
        Assert.Equal("parcels", set.Json["featureClass"]!.GetValue<string>());
        Assert.Equal("[0,0,50,10]", set.Json["bbox"]!.ToJsonString());
        Assert.Contains(set.Json["fields"]!.AsArray(), f => f!["name"]!.GetValue<string>() == "properties.landuse" && f["type"]!.GetValue<string>() == "string");
        Assert.Contains(set.Json["fields"]!.AsArray(), f => f!["name"]!.GetValue<string>() == "geometry" && f["type"]!.GetValue<string>() == "wkb");
        Assert.Equal(5, (await ToItemsAsync(set)).Count);
    }

    [Fact]
    public void Stored_feature_set_output_of_read_features_migrates_to_record_set_on_demand()
    {
        var migrated = new ReadFeaturesNode().MigrateParameters(1, new JsonObject { ["featureClass"] = "parcels", ["output"] = "featureSet" });

        Assert.Equal("recordSetOnDemand", migrated["output"]!.GetValue<string>());
        Assert.Equal("features", new ReadFeaturesNode().MigrateParameters(1, new JsonObject { ["output"] = "features" })["output"]!.GetValue<string>());
    }
}

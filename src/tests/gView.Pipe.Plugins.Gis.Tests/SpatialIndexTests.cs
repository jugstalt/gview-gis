using gView.DataSources.Fdb.SQLite;
using gView.Framework.Core.Data;
using gView.Framework.Core.FDB;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using gView.Framework.Data.Filters;
using gView.Framework.Geometry;
using gView.Pipe.Abstraction;
using System.Text.Json.Nodes;
using Path = System.IO.Path;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>The spatial index of a gView FDB (SQLite, BinaryTree2) as the nodes create and keep it (gView ADR 0008).</summary>
public sealed class SpatialIndexTests : IAsyncLifetime
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "gview-pipe-gis-tests", Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, object> _credentials = new();
    private string _file = "";

    static private readonly JsonArray Bounds = new(0, -100, 1000, 100);

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        new GisPluginStartup().ConfigureServices(new Microsoft.Extensions.DependencyInjection.ServiceCollection());

        _file = Path.Combine(_folder, "grid.fdb");
        var database = new SQLiteFDB();
        Assert.True(database.Create(_file), database.LastErrorMessage);
        Assert.True(await database.Open(_file), database.LastErrorMessage);
        Assert.True(await database.CreateDataset("grid", null!) >= 0, database.LastErrorMessage);
        // a feature class as gView creates it without a definition: no index yet
        var fields = new FieldCollection();
        fields.Add(new Field("line_id", FieldType.String, 20));
        Assert.True(await database.CreateFeatureClass("grid", "lines", new GeometryDef(GeometryType.Polyline), fields) >= 0, database.LastErrorMessage);
        database.Dispose();

        _credentials["test"] = new GisDatasourceCredential
        {
            Type = GisDatasourceType.FdbSqlite,
            ConnectionString = $"Data Source={_file};dsname=grid",
            AllowSchemaChanges = true
        };
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        return Task.CompletedTask;
    }

    static private JsonObject Line(string id, double x)
        => new()
        {
            ["type"] = "Feature",
            ["geometry"] = new JsonObject { ["type"] = "LineString", ["coordinates"] = new JsonArray(new JsonArray(x, 0), new JsonArray(x + 10, 5)) },
            ["properties"] = new JsonObject { ["line_id"] = id }
        };

    static private readonly JsonObject Schema = new()
    {
        ["geometryType"] = "polyline",
        ["fields"] = new JsonArray(new JsonObject { ["name"] = "line_id", ["type"] = "text", ["size"] = 20 })
    };

    private Task<List<JsonObject>> FeatureClassAsync(object parameters)
        => FakeNodeContext.RunAsync(new FeatureClassNode(), parameters, _credentials, new JsonObject());

    private Task<List<JsonObject>> WriteAsync(string featureClass, string spatialIndex, params JsonObject[] features)
        => FakeNodeContext.RunAsync(new WriteFeaturesNode(), new { credentialId = "test", featureClass, mode = "insert", spatialIndex }, _credentials, features);

    /// <summary>The index of a feature class, the node ids of its features by line_id and its extent, read from the FDB.</summary>
    private async Task<(FdbSpatialIndexInfo Info, Dictionary<string, long> Nids, IEnvelope? Extent)> IndexAsync(string name)
    {
        using var database = new SQLiteFDB();
        Assert.True(await database.Open(_file), database.LastErrorMessage);

        var info = await database.SpatialIndexInfo(name);
        Assert.NotNull(info);

        var featureClass = await database.GetFeatureclass(name);
        var filter = new QueryFilter();
        filter.AddField("line_id");
        filter.AddField("FDB_NID");
        var nids = new Dictionary<string, long>();
        using (var cursor = await featureClass.GetFeatures(filter))
        {
            IFeature feature;
            while ((feature = await cursor.NextFeature()) is not null)
            {
                nids[Convert.ToString(feature["line_id"])!] = Convert.ToInt64(feature["FDB_NID"]);
            }
        }

        var extent = await database.QueryExtent(name);
        return (info, nids, Envelope.IsNull(extent) ? null : extent);
    }

    static private void AssertBounds(IEnvelope? bounds, double minX, double minY, double maxX, double maxY)
    {
        Assert.NotNull(bounds);
        Assert.Equal([minX, minY, maxX, maxY], [bounds.MinX, bounds.MinY, bounds.MaxX, bounds.MaxY]);
    }

    [Fact]
    public async Task Create_with_bounds_defines_a_BinaryTree2_that_places_the_inserted_features()
    {
        await FeatureClassAsync(new { credentialId = "test", operation = "create", featureClass = "net", schema = Schema, indexBounds = Bounds, indexLevels = 12 });

        var (created, _, _) = await IndexAsync("net");
        Assert.True(created.Exists);
        Assert.Equal(GeometryStorageType.Classic, created.StorageType);
        AssertBounds(created.Bounds, 0, -100, 1000, 100);
        Assert.Equal(12, created.Levels);

        await WriteAsync("net", "auto", Line("L-1", 100), Line("L-2", 600));

        var (info, nids, extent) = await IndexAsync("net");
        AssertBounds(info.Bounds, 0, -100, 1000, 100);
        Assert.All(nids.Values, nid => Assert.NotEqual(0, nid));
        AssertBounds(extent, 100, 0, 610, 5);
    }

    [Fact]
    public async Task Bounds_as_JSON_text_are_read_too()
    {
        await FeatureClassAsync(new { credentialId = "test", operation = "create", featureClass = "net", schema = Schema, indexBounds = "[0, -100, 1000, 100]" });

        var (info, _, _) = await IndexAsync("net");
        AssertBounds(info.Bounds, 0, -100, 1000, 100);
        Assert.InRange(info.Levels, 8, 30);
    }

    [Fact]
    public async Task Writing_with_Auto_builds_the_missing_index_from_the_data()
    {
        Assert.False((await IndexAsync("lines")).Info.Exists);

        await WriteAsync("lines", "auto", Line("L-1", 100), Line("L-2", 600), Line("L-3", 900));

        var (info, nids, extent) = await IndexAsync("lines");
        Assert.True(info.Exists);
        AssertBounds(info.Bounds, 100, 0, 910, 5);
        Assert.InRange(info.Levels, 8, 30);
        Assert.Equal(3, nids.Count);
        Assert.All(nids.Values, nid => Assert.NotEqual(0, nid));
        AssertBounds(extent, 100, 0, 910, 5);
    }

    [Fact]
    public async Task Never_leaves_a_missing_index_missing_but_sets_the_extent()
    {
        await WriteAsync("lines", "never", Line("L-1", 100));

        var (info, _, extent) = await IndexAsync("lines");
        Assert.False(info.Exists);
        AssertBounds(extent, 100, 0, 110, 5);
    }

    [Fact]
    public async Task Features_outside_the_bounds_rebuild_with_Auto_but_not_with_Never()
    {
        await FeatureClassAsync(new { credentialId = "test", operation = "create", featureClass = "net", schema = Schema, indexBounds = Bounds, indexLevels = 12 });
        await WriteAsync("net", "auto", Line("L-1", 100));

        // Never: the outside feature lands in the root node, only the extent grows
        await WriteAsync("net", "never", Line("L-2", 5000));
        var (kept, keptNids, keptExtent) = await IndexAsync("net");
        AssertBounds(kept.Bounds, 0, -100, 1000, 100);
        Assert.Equal(0, keptNids["L-2"]);
        AssertBounds(keptExtent, 100, 0, 5010, 5);

        // Auto: new bounds from the data, the levels set before stay
        await WriteAsync("net", "auto", Line("L-3", 8000));
        var (rebuilt, nids, extent) = await IndexAsync("net");
        AssertBounds(rebuilt.Bounds, 100, 0, 8010, 5);
        Assert.Equal(12, rebuilt.Levels);
        Assert.All(nids.Values, nid => Assert.NotEqual(0, nid));
        AssertBounds(extent, 100, 0, 8010, 5);
    }

    [Fact]
    public async Task Inside_the_bounds_Auto_doesnt_rebuild()
    {
        await FeatureClassAsync(new { credentialId = "test", operation = "create", featureClass = "net", schema = Schema, indexBounds = Bounds, indexLevels = 12 });
        await WriteAsync("net", "auto", Line("L-1", 100));
        await WriteAsync("net", "auto", Line("L-2", 300));

        // a rebuild would have taken the bounds of the data
        var (info, _, extent) = await IndexAsync("net");
        AssertBounds(info.Bounds, 0, -100, 1000, 100);
        AssertBounds(extent, 100, 0, 310, 5);
    }

    [Fact]
    public async Task Rebuild_spatial_index_takes_bounds_and_levels_or_the_data()
    {
        await WriteAsync("lines", "never", Line("L-1", 100), Line("L-2", 600));

        var fromData = Assert.Single(await FeatureClassAsync(new { credentialId = "test", operation = "rebuildSpatialIndex", featureClass = "lines" }));
        Assert.Equal("lines", fromData["name"]!.GetValue<string>());
        Assert.Equal("[100,0,610,5]", fromData["bounds"]!.ToJsonString());

        var given = Assert.Single(await FeatureClassAsync(new { credentialId = "test", operation = "rebuildSpatialIndex", featureClass = "lines", indexBounds = Bounds, indexLevels = 10 }));
        Assert.Equal("[0,-100,1000,100]", given["bounds"]!.ToJsonString());
        Assert.Equal(10, given["levels"]!.GetValue<int>());

        var (_, nids, _) = await IndexAsync("lines");
        Assert.All(nids.Values, nid => Assert.NotEqual(0, nid));
    }

    [Fact]
    public async Task Create_if_not_exists_leaves_an_existing_class_without_index_as_it_is()
    {
        await FeatureClassAsync(new { credentialId = "test", operation = "createIfNotExists", featureClass = "lines", schema = Schema, indexBounds = Bounds });

        Assert.False((await IndexAsync("lines")).Info.Exists);
    }

    [Fact]
    public async Task Copy_takes_the_index_of_a_gView_FDB_source()
    {
        await WriteAsync("lines", "never", Line("L-1", 100), Line("L-2", 600));
        await FeatureClassAsync(new { credentialId = "test", operation = "rebuildSpatialIndex", featureClass = "lines", indexBounds = new JsonArray(-500, -500, 1500, 500), indexLevels = 10 });

        await FakeNodeContext.RunAsync(new CopyFeatureClassNode(),
            new { sourceCredentialId = "test", sourceFeatureClass = "lines", targetCredentialId = "test", targetFeatureClass = "lines_copy" },
            _credentials, new JsonObject());

        var (info, nids, extent) = await IndexAsync("lines_copy");
        AssertBounds(info.Bounds, -500, -500, 1500, 500);
        Assert.Equal(10, info.Levels);
        Assert.Equal(2, nids.Count);
        Assert.All(nids.Values, nid => Assert.NotEqual(0, nid));
        AssertBounds(extent, 100, 0, 610, 5);
    }

    [Fact]
    public async Task Invalid_bounds_are_an_error()
    {
        await Assert.ThrowsAsync<PipeException>(() => FeatureClassAsync(new
        {
            credentialId = "test", operation = "create", featureClass = "net", schema = Schema, indexBounds = new JsonArray(10, 0, 5, 10)
        }));
    }

    [Theory]
    [InlineData(0, 16)]
    [InlineData(1_000, 8)]
    [InlineData(5_000_000, 16)]
    [InlineData(long.MaxValue, 30)]
    public async Task Auto_levels_follow_the_count(long count, int levels)
    {
        using var database = new SQLiteFDB();
        Assert.True(await database.Open(_file), database.LastErrorMessage);
        Assert.Equal(levels, ((IFDBSpatialIndexMaintenance)database).AutoSpatialIndexLevels(count));
    }
}

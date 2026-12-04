using gView.DataSources.Fdb.SQLite;
using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using gView.Framework.Geometry;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using System.Diagnostics;
using Xunit.Abstractions;
using Path = System.IO.Path;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>
/// Read → Dissolve → Write over many polygons, with items or with feature sets (gView ADR 0006). Runs only with
/// GVIEW_PIPE_BENCH=items or =sets (one mode per process, for the peak memory); GVIEW_PIPE_BENCH_SIZE is the side of
/// the grid of squares (default 300, i.e. 90,000 polygons with 32 vertices each), 10 groups of land use.
/// The database is kept in %TEMP%\gview-pipe-bench between runs.
/// </summary>
public sealed class FeatureSetBenchmark(ITestOutputHelper output)
{
    [Fact]
    public async Task Read_dissolve_write()
    {
        var mode = Environment.GetEnvironmentVariable("GVIEW_PIPE_BENCH");
        if (mode is not ("items" or "sets"))
        {
            return;
        }
        var size = int.TryParse(Environment.GetEnvironmentVariable("GVIEW_PIPE_BENCH_SIZE"), out var s) ? s : 300;

        new GisPluginStartup().ConfigureServices(new Microsoft.Extensions.DependencyInjection.ServiceCollection());
        var file = await DatabaseAsync(size);
        var credentials = new Dictionary<string, object>
        {
            ["bench"] = new GisDatasourceCredential { Type = GisDatasourceType.FdbSqlite, ConnectionString = $"Data Source={file};dsname=bench", AllowSchemaChanges = true }
        };
        var store = new TestBinaryStore();
        var watch = Stopwatch.StartNew();
        void Step(string name)
        {
            GC.Collect();
            output.WriteLine($"{mode} {size * size:N0}: {name} after {watch.Elapsed.TotalSeconds:N1} s, managed {GC.GetTotalMemory(false) / 1048576.0:N0} MB, peak working set {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0:N0} MB");
        }

        await FakeNodeContext.RunAsync(new FeatureClassNode(), new { credentialId = "bench", featureClass = "result", operation = "truncate" }, credentials, new System.Text.Json.Nodes.JsonObject());
        var read = await FakeNodeContext.RunItemsAsync(new ReadFeaturesNode(), new { credentialId = "bench", featureClass = "squares", output = mode == "sets" ? "recordSetOnDemand" : "features" }, credentials, store, new PipeItem());
        Step($"read ({read.Count:N0} items)");
        var dissolved = await FakeNodeContext.RunItemsAsync(new SpatialAggregateNode(), new { operation = "dissolve", groupBy = new[] { "landuse" }, aggregates = new Dictionary<string, string> { ["parts"] = "count" } },
            credentials, store, read.ToArray());
        Step($"dissolved ({dissolved.Count:N0} items)");
        var written = await FakeNodeContext.RunItemsAsync(new WriteFeaturesNode(), new { credentialId = "bench", featureClass = "result", mode = "insert" }, credentials, store, dissolved.ToArray());
        Step($"written ({written.Count:N0} items)");
        GC.KeepAlive(read);
    }

    /// <summary>A grid of squares, each with 8 vertices per side; land use in 10 bands of columns.</summary>
    static private async Task<string> DatabaseAsync(int size)
    {
        var folder = Path.Combine(Path.GetTempPath(), "gview-pipe-bench");
        var file = Path.Combine(folder, $"bench-{size}.fdb");
        if (File.Exists(file))
        {
            return file;
        }
        Directory.CreateDirectory(folder);

        var database = new SQLiteFDB();
        Assert.True(database.Create(file), database.LastErrorMessage);
        Assert.True(await database.Open(file), database.LastErrorMessage);
        Assert.True(await database.CreateDataset("bench", null!) >= 0, database.LastErrorMessage);
        foreach (var name in new[] { "squares", "result" })
        {
            var fields = new FieldCollection();
            fields.Add(new Field("landuse", FieldType.String, 20));
            fields.Add(new Field("parts", FieldType.integer));
            Assert.True(await database.CreateFeatureClass("bench", name, new GeometryDef(GeometryType.Polygon), fields) >= 0, database.LastErrorMessage);
        }
        var featureClass = (IFeatureClass)(await (await database.GetDataset("bench"))!.Element("squares"))!.Class;

        var batch = new List<IFeature>();
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                var points = new List<IPoint>();
                double x = column * 10, y = row * 10;
                for (var i = 0; i < 8; i++) points.Add(new Point(x + i * 1.25, y));
                for (var i = 0; i < 8; i++) points.Add(new Point(x + 10, y + i * 1.25));
                for (var i = 0; i < 8; i++) points.Add(new Point(x + 10 - i * 1.25, y + 10));
                for (var i = 0; i < 8; i++) points.Add(new Point(x, y + 10 - i * 1.25));
                var feature = new Feature { Shape = new Polygon(new Ring(points)) };
                feature.Fields.Add(new FieldValue("landuse", $"use-{column * 10 / size}"));
                batch.Add(feature);
            }
            if (batch.Count >= 10_000 || row == size - 1)
            {
                Assert.True(await database.Insert(featureClass, batch), database.LastErrorMessage);
                batch.Clear();
            }
        }
        database.Dispose();
        return file;
    }
}

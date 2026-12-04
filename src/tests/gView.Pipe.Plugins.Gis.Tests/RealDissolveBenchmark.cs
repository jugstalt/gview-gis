using gView.Framework.Core.Data;
using gView.Framework.Data.Filters;
using gView.Pipe.Plugins.Gis.FeatureSets;
using SpatialNET;
using System.Diagnostics;
using Xunit.Abstractions;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>
/// A dissolve of a real feature class of a SQLite FDB as the Spatial Aggregate node does it over a feature set: read
/// sorted by the group field, group by group. Runs only with GVIEW_PIPE_PROBE_FDB, GVIEW_PIPE_PROBE_DATASET,
/// GVIEW_PIPE_PROBE_CLASS and GVIEW_PIPE_PROBE_GROUP (the field); GVIEW_PIPE_PROBE_LIMIT reads only that many.
/// </summary>
public sealed class RealDissolveBenchmark(ITestOutputHelper output)
{
    [Fact]
    public async Task Dissolve_by_group()
    {
        var file = Environment.GetEnvironmentVariable("GVIEW_PIPE_PROBE_FDB");
        var datasetName = Environment.GetEnvironmentVariable("GVIEW_PIPE_PROBE_DATASET");
        var className = Environment.GetEnvironmentVariable("GVIEW_PIPE_PROBE_CLASS");
        var groupField = Environment.GetEnvironmentVariable("GVIEW_PIPE_PROBE_GROUP");
        if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(datasetName) || string.IsNullOrEmpty(className) || string.IsNullOrEmpty(groupField))
        {
            return;
        }
        var limit = int.TryParse(Environment.GetEnvironmentVariable("GVIEW_PIPE_PROBE_LIMIT"), out var l) ? l : 0;

        new GisPluginStartup().ConfigureServices(new Microsoft.Extensions.DependencyInjection.ServiceCollection());
        using var fdb = new gView.DataSources.Fdb.SQLite.SQLiteFDB();
        Assert.True(await fdb.Open(file), fdb.LastErrorMessage);
        var featureClass = (IFeatureClass)(await (await fdb.GetDataset(datasetName))!.Element(className))!.Class;

        var watch = Stopwatch.StartNew();
        var last = watch.Elapsed;
        void Log(string text)
        {
            output.WriteLine($"{watch.Elapsed.TotalSeconds,7:N1} s (+{(watch.Elapsed - last).TotalSeconds:N1}) {text}, peak working set {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576.0:N0} MB");
            last = watch.Elapsed;
        }

        var dissolve = new GisDissolve([groupField], [("parts", "count", null)], null) { Uniting = Log, Diagnostics = Log };
        var filter = new QueryFilter { SubFields = $"{featureClass.IDFieldName},{featureClass.ShapeFieldName},{groupField}", OrderBy = groupField };
        if (limit > 0)
        {
            filter.Limit = limit;
        }
        if (Environment.GetEnvironmentVariable("GVIEW_PIPE_PROBE_WHERE") is { Length: > 0 } where)
        {
            filter.WhereClause = where;
        }
        var results = new List<GisFeature>();
        long count = 0;
        using (var cursor = await featureClass.GetFeatures(filter))
        {
            IFeature? feature;
            while ((feature = await cursor.NextFeature()) is not null)
            {
                if (count++ == 0)
                {
                    Log("first feature");
                }
                var gis = GisFeature.FromGView(feature, featureClass, null);
                if (dissolve.AddSorted(gis.Properties, gis.Id, gis.Wkb) is { } ended)
                {
                    results.Add(ended);
                }
            }
        }
        Log($"{count:N0} features read");
        results.AddRange(dissolve.Finish());
        Log($"{results.Count} groups dissolved");

        foreach (var result in results.OrderByDescending(r => r.Properties["parts"]!.GetValue<long>()).Take(8))
        {
            var geometry = result.Geometry();
            output.WriteLine($"  {result.Properties[groupField]}: {result.Properties["parts"]} parts in, {result.Wkb!.Length / 1024:N0} KB WKB out, area {geometry?.Area():N0}");
        }
    }
}

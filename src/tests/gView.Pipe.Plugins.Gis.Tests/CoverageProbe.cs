using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.Data.Filters;
using gView.Framework.Geometry;
using Xunit.Abstractions;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>
/// Whether real polygons form a coverage: reads a window of a feature class of a SQLite FDB and counts how many ring
/// segments are shared exactly by two polygons. Runs only with GVIEW_PIPE_PROBE_FDB (file), GVIEW_PIPE_PROBE_DATASET
/// and GVIEW_PIPE_PROBE_CLASS; GVIEW_PIPE_PROBE_HALF is half the side of the window (default 400).
/// </summary>
public sealed class CoverageProbe(ITestOutputHelper output)
{
    [Fact]
    public async Task Segments_shared_by_neighbours()
    {
        var file = Environment.GetEnvironmentVariable("GVIEW_PIPE_PROBE_FDB");
        var datasetName = Environment.GetEnvironmentVariable("GVIEW_PIPE_PROBE_DATASET");
        var className = Environment.GetEnvironmentVariable("GVIEW_PIPE_PROBE_CLASS");
        if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(datasetName) || string.IsNullOrEmpty(className))
        {
            return;
        }
        var half = double.TryParse(Environment.GetEnvironmentVariable("GVIEW_PIPE_PROBE_HALF"), out var h) ? h : 400;

        new GisPluginStartup().ConfigureServices(new Microsoft.Extensions.DependencyInjection.ServiceCollection());
        using var fdb = new gView.DataSources.Fdb.SQLite.SQLiteFDB();
        Assert.True(await fdb.Open(file), fdb.LastErrorMessage);
        var dataset = await fdb.GetDataset(datasetName);
        var featureClass = (IFeatureClass)(await dataset!.Element(className))!.Class;
        var extent = featureClass.Envelope;
        double cx = (extent.MinX + extent.MaxX) / 2, cy = (extent.MinY + extent.MaxY) / 2;
        output.WriteLine($"extent {extent.MinX:N0} {extent.MinY:N0} {extent.MaxX:N0} {extent.MaxY:N0}");

        var filter = new SpatialFilter
        {
            Geometry = new Envelope(cx - half, cy - half, cx + half, cy + half),
            SpatialRelation = spatialRelation.SpatialRelationEnvelopeIntersects,
            SubFields = "*"
        };
        var segments = new Dictionary<(double, double, double, double), int>();
        long polygons = 0, rings = 0, vertices = 0;
        using (var cursor = await featureClass.GetFeatures(filter))
        {
            IFeature? feature;
            while ((feature = await cursor.NextFeature()) is not null)
            {
                if (feature.Shape is not IPolygon polygon)
                {
                    continue;
                }
                polygons++;
                for (var r = 0; r < polygon.RingCount; r++)
                {
                    rings++;
                    var ring = polygon[r];
                    vertices += ring.PointCount;
                    for (var i = 0; i < ring.PointCount; i++)
                    {
                        // rings may or may not repeat their first point: take the closing segment too
                        var (a, b) = (ring[i], ring[(i + 1) % ring.PointCount]);
                        if (a.X == b.X && a.Y == b.Y)
                        {
                            continue;
                        }
                        var key = a.X < b.X || (a.X == b.X && a.Y <= b.Y) ? (a.X, a.Y, b.X, b.Y) : (b.X, b.Y, a.X, a.Y);
                        segments[key] = segments.GetValueOrDefault(key) + 1;
                    }
                }
            }
        }
        var once = segments.Values.Count(c => c == 1);
        var twice = segments.Values.Count(c => c == 2);
        var more = segments.Values.Count(c => c > 2);
        output.WriteLine($"{polygons:N0} polygons, {rings:N0} rings, {vertices:N0} vertices, {segments.Count:N0} segments: once {once:N0}, twice {twice:N0}, more {more:N0}");
        output.WriteLine($"shared exactly: {100.0 * twice * 2 / (once + twice * 2):N1} % of the segment uses");
    }
}

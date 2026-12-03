using gView.Pipe.Plugins.Gis.FeatureSets;
using SpatialNET;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace gView.Pipe.Plugins.Gis.Tests;

/// <summary>
/// How the order of the features changes a dissolve: squares of a grid in rows (neighbours one after the other) or
/// shuffled (as a table sorted by another field gives them). Runs only with GVIEW_PIPE_BENCH=order;
/// GVIEW_PIPE_BENCH_SIZE is the side of the grid (default 200, i.e. 40,000 squares).
/// </summary>
public sealed class DissolveOrderBenchmark(ITestOutputHelper output)
{
    [Fact]
    public void Ordered_and_shuffled()
    {
        if (Environment.GetEnvironmentVariable("GVIEW_PIPE_BENCH") != "order")
        {
            return;
        }
        var size = int.TryParse(Environment.GetEnvironmentVariable("GVIEW_PIPE_BENCH_SIZE"), out var s) ? s : 200;

        var squares = new List<IGeometry2D>();
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                double x = column * 10, y = row * 10;
                var points = new List<JsonNode?>();
                for (var i = 0; i < 8; i++) points.Add(new JsonArray(x + i * 1.25, y));
                for (var i = 0; i < 8; i++) points.Add(new JsonArray(x + 10, y + i * 1.25));
                for (var i = 0; i < 8; i++) points.Add(new JsonArray(x + 10 - i * 1.25, y + 10));
                for (var i = 0; i < 8; i++) points.Add(new JsonArray(x, y + 10 - i * 1.25));
                points.Add(new JsonArray(x, y));
                squares.Add(GisSpatial.Geometry(new JsonObject { ["type"] = "Polygon", ["coordinates"] = new JsonArray(new JsonArray(points.ToArray())) })!);
            }
        }

        var shuffled = squares.OrderBy(_ => Random.Shared.Next()).ToList();
        // shuffled, then sorted along a Morton curve of the envelope centers: neighbours come close again
        var morton = shuffled.OrderBy(g =>
        {
            var e = g.Envelope();
            ulong x = (ulong)((e.MinX + e.MaxX) / 2 / 10), y = (ulong)((e.MinY + e.MaxY) / 2 / 10), key = 0;
            for (var bit = 0; bit < 32; bit++)
            {
                key |= ((x >> bit) & 1) << (2 * bit) | ((y >> bit) & 1) << (2 * bit + 1);
            }
            return key;
        }).ToList();
        foreach (var (name, geometries) in new[] { ("rows", squares), ("shuffled", shuffled), ("morton", morton) })
        {
            var watch = Stopwatch.StartNew();
            var dissolve = new GisDissolve([], [], null);
            foreach (var geometry in geometries)
            {
                dissolve.Add(new JsonObject(), null, GisFeature.ToWkb(geometry));
            }
            var added = watch.Elapsed.TotalSeconds;
            var result = dissolve.Finish().Single();
            output.WriteLine($"{name} {geometries.Count:N0}: blocks {added:N1} s, total {watch.Elapsed.TotalSeconds:N1} s, area {result.Geometry()!.Area():N0}");
        }
    }
}

using gView.Framework.Core.Data;
using gView.Framework.Core.FDB;
using gView.Framework.Core.Geometry;
using gView.Framework.Geometry;
using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Nodes;
using Microsoft.Extensions.Logging;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

public enum GisSpatialIndexMode
{
    [PipeEnumValue("Rebuilds the index of a gView FDB only when it has none or new features lie outside its bounds; else only the extent grows")]
    Auto,

    [PipeEnumValue("Always rebuilds the index of a gView FDB after writing, e.g. after large changes; not for workflows that write the same feature class at the same time")]
    Always,

    [PipeEnumValue("Never rebuilds the index; only the extent of the feature class grows")]
    Never
}

/// <summary>
/// The spatial index of a feature class in a gView feature database (gView ADR 0008): a BinaryTree2 with bounds and
/// levels, or the database's own index of a native storage. Other data sources keep their index themselves.
/// </summary>
static internal class GisSpatialIndex
{
    /// <summary>Whether the feature class has geometries to index; tables and networks have none.</summary>
    static public bool HasGeometry(IFeatureClass featureClass)
        => featureClass.GeometryType is not (GeometryType.Unknown or GeometryType.Network);

    /// <summary>The bounds of a parameter: [minx, miny, maxx, maxy], also as JSON text; null when empty.</summary>
    static public IEnvelope? Bounds(JsonNode? node)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }
            try
            {
                node = JsonNode.Parse(text);
            }
            catch (System.Text.Json.JsonException)
            {
                throw new PipeException("The index bounds need four numbers: [minx, miny, maxx, maxy]");
            }
        }
        if (node is null)
        {
            return null;
        }
        if (node is not JsonArray bbox || bbox.Count != 4 || bbox.Any(v => v is not JsonValue number || !number.TryGetValue<double>(out _)))
        {
            throw new PipeException("The index bounds need four numbers: [minx, miny, maxx, maxy]");
        }

        var b = bbox.Select(v => v!.GetValue<double>()).ToArray();
        if (b[0] >= b[2] || b[1] >= b[3])
        {
            throw new PipeException("The index bounds need minx < maxx and miny < maxy");
        }
        return new Envelope(b[0], b[1], b[2], b[3]);
    }

    /// <summary>The index definition a new feature class inherits, e.g. that of the source of a copy.</summary>
    /// <param name="StorageType">The storage the definition is for; null fits every storage.</param>
    /// <param name="FeatureCount">Features of the source for the levels when <paramref name="Levels"/> is 0.</param>
    internal sealed record Inherited(IEnvelope Bounds, int Levels, GeometryStorageType? StorageType, long FeatureCount);

    /// <summary>
    /// Sets the index of a feature class that was just created: bounds and levels of the parameters, else the inherited
    /// definition, else the default of the dataset. Without bounds a BinaryTree2 stays undefined, and the first writing
    /// with Auto builds it from the data; a native index that needs no bounds is created at once.
    /// </summary>
    static public async Task ApplyOnCreateAsync(IFeatureDataset dataset, string name, IEnvelope? bounds, int levels, Inherited? inherited, ILogger logger)
    {
        if (dataset.Database is not IFDBSpatialIndexMaintenance maintenance)
        {
            if (bounds is not null || levels > 0)
            {
                logger.LogWarning("Index bounds and levels apply to gView feature databases only; {Provider} keeps its index itself", dataset.ProviderName);
            }
            return;
        }

        var info = await maintenance.SpatialIndexInfo(name)
            ?? throw new PipeException($"Can't read the spatial index of '{name}': {maintenance.LastErrorMessage}");
        var source = "parameters";

        if (bounds is null && inherited is not null && (inherited.StorageType is null || inherited.StorageType == info.StorageType))
        {
            (bounds, source) = (inherited.Bounds, "source");
            levels = levels > 0 ? levels
                : inherited.Levels > 0 ? inherited.Levels
                : maintenance.AutoSpatialIndexLevels(inherited.FeatureCount);
        }
        if (bounds is null && dataset.Database is IFDBDatabase fdb
            && await fdb.SpatialIndexDef(dataset.DatasetName) is { } datasetDef && !Envelope.IsNull(datasetDef.SpatialIndexBounds))
        {
            (bounds, source) = (datasetDef.SpatialIndexBounds, "dataset");
            levels = levels > 0 ? levels : datasetDef.Levels;
        }

        if (bounds is null && info.HasFixedBounds)
        {
            logger.LogInformation("The spatial index of {FeatureClass} is built from the data when features are written", name);
            return;
        }

        if (!await maintenance.ApplySpatialIndex(name, bounds, levels))
        {
            throw new PipeException($"Can't create the spatial index of '{name}': {maintenance.LastErrorMessage}");
        }
        logger.LogInformation("Spatial index of {FeatureClass} created ({Storage}, bounds of the {Source})", name, info.StorageType, bounds is null ? "database" : source);
    }

    /// <summary>
    /// Keeps the index of a feature class up to date after writing: rebuilds it as the mode says, else lets the
    /// extent grow by the written features.
    /// </summary>
    static public async Task AfterWriteAsync(IPipeNodeContext context, IFeatureDataset dataset, IFeatureClass featureClass, GisSpatialIndexMode mode,
        IEnvelope? written, CancellationToken cancellationToken)
    {
        if (!HasGeometry(featureClass))
        {
            return;
        }
        if (dataset.Database is not IFDBSpatialIndexMaintenance maintenance)
        {
            if (mode == GisSpatialIndexMode.Always)
            {
                context.Logger.LogWarning("Spatial index Always applies to gView feature databases only; {Provider} keeps its index itself", dataset.ProviderName);
            }
            return;
        }

        var info = await maintenance.SpatialIndexInfo(featureClass.Name)
            ?? throw new PipeException($"Can't read the spatial index of '{featureClass.Name}': {maintenance.LastErrorMessage}");

        var reason = mode switch
        {
            GisSpatialIndexMode.Always => "Always",
            GisSpatialIndexMode.Auto when !info.Exists => "it has none",
            GisSpatialIndexMode.Auto when info.HasFixedBounds && written is not null && !Contains(info.Bounds, written) => "features lie outside its bounds",
            _ => null
        };

        if (reason is null)
        {
            if (written is not null && !await maintenance.ExtendFeatureClassExtent(featureClass.Name, written))
            {
                throw new PipeException($"Can't set the extent of '{featureClass.Name}': {maintenance.LastErrorMessage}");
            }
            return;
        }

        context.Logger.LogInformation("Rebuilding the spatial index of {FeatureClass}: {Reason}", featureClass.Name, reason);
        // new bounds from the data; levels set before are kept, else they follow the count
        await RebuildAsync(context, maintenance, featureClass.Name, null, info.Exists ? info.Levels : 0, cancellationToken);
    }

    /// <summary>Rebuilds the index of a feature class, with the progress on the node.</summary>
    static public async Task<JsonObject> RebuildAsync(IPipeNodeContext context, IFeatureDataset dataset, string name, IEnvelope? bounds, int levels,
        CancellationToken cancellationToken)
        => dataset.Database is IFDBSpatialIndexMaintenance maintenance
            ? await RebuildAsync(context, maintenance, name, bounds, levels, cancellationToken)
            : throw new PipeException($"Only a gView feature database has a spatial index to rebuild; {dataset.ProviderName} keeps its index itself");

    static private async Task<JsonObject> RebuildAsync(IPipeNodeContext context, IFDBSpatialIndexMaintenance maintenance, string name, IEnvelope? bounds,
        int levels, CancellationToken cancellationToken)
    {
        var started = Environment.TickCount64;
        string? phase = null;
        var progress = new SyncProgress(p =>
        {
            if (p.Phase != phase)
            {
                phase = p.Phase;
                context.Logger.LogInformation("{Phase} of {FeatureClass}", p.Phase, name);
            }
            context.ReportProgress(new PipeNodeProgress(p.Position, p.Count > 0 ? p.Count : null, p.Phase));
        });

        if (!await maintenance.RebuildSpatialIndex(name, bounds, levels, progress, cancellationToken))
        {
            throw new PipeException($"Can't rebuild the spatial index of '{name}': {maintenance.LastErrorMessage}");
        }

        var info = await maintenance.SpatialIndexInfo(name);
        var seconds = Math.Round((Environment.TickCount64 - started) / 1000.0, 2);
        context.Logger.LogInformation("Spatial index of {FeatureClass} rebuilt in {Seconds:0.0} s", name, seconds);

        var result = new JsonObject
        {
            ["name"] = name,
            ["storage"] = info?.StorageType.ToString(),
            ["seconds"] = seconds
        };
        if (info is { HasFixedBounds: true } && !Envelope.IsNull(info.Bounds))
        {
            result["bounds"] = new JsonArray(info.Bounds.MinX, info.Bounds.MinY, info.Bounds.MaxX, info.Bounds.MaxY);
        }
        if (info is { Levels: > 0 })
        {
            result["levels"] = info.Levels;
        }
        return result;
    }

    /// <summary>Unites the envelope of a geometry with the envelope so far.</summary>
    static public IEnvelope? Union(IEnvelope? envelope, IGeometry? geometry)
    {
        if (geometry?.Envelope is not { } add || Envelope.IsNull(add))
        {
            return envelope;
        }
        if (envelope is null)
        {
            return new Envelope(add);
        }
        envelope.Union(add);
        return envelope;
    }

    static private bool Contains(IEnvelope? bounds, IEnvelope envelope)
        => bounds is not null && !Envelope.IsNull(bounds)
           && envelope.MinX >= bounds.MinX && envelope.MinY >= bounds.MinY
           && envelope.MaxX <= bounds.MaxX && envelope.MaxY <= bounds.MaxY;

    // reports on the thread of the rebuild, not on the thread pool like Progress<T>
    private sealed class SyncProgress(Action<FdbSpatialIndexProgress> report) : IProgress<FdbSpatialIndexProgress>
    {
        public void Report(FdbSpatialIndexProgress value) => report(value);
    }
}

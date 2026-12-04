using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Plugins.Gis.FeatureSets;
using Microsoft.Extensions.Logging;
using System.ComponentModel.DataAnnotations;

namespace gView.Pipe.Plugins.Gis;

public enum GisFeatureSetOperation
{
    [PipeEnumValue("Reads the records once and keeps them for this run, so the nodes behind read from there instead of the data source each")]
    Cache,

    [PipeEnumValue("Turns the records into GeoJSON items; use Limit to look at the first ones", Label = "To items")]
    ToItems,

    [PipeEnumValue("Turns GeoJSON items into a record set with the geometry as WKB", Label = "From items")]
    FromItems
}

public enum GisFeatureSetKeepIn
{
    [PipeEnumValue("In memory: fastest to read again, up to 2 GB")]
    Memory,

    [PipeEnumValue("In a temp folder of the run, deleted when it ends: for more features than fit into memory", Label = "Temp folder")]
    TempFolder
}

public sealed class FeatureSetParameters
{
    [PipeParameter(Label = "Operation", Order = 1, Expressions = false, Description = "What to do with the record sets or items of the input")]
    public GisFeatureSetOperation Operation { get; set; } = GisFeatureSetOperation.Cache;

    [PipeParameter(Label = "Keep in", Order = 2, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["cache", "fromItems"],
        Description = "Where the records of the new set are kept until the run ends")]
    public GisFeatureSetKeepIn KeepIn { get; set; } = GisFeatureSetKeepIn.TempFolder;

    [PipeParameter(Label = "Limit", Order = 3, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["toItems"],
        Description = "At most this many items, e.g. 100 to look at the first records; 0 turns all of them into items")]
    [Range(0, int.MaxValue)]
    public int Limit { get; set; }
}

/// <summary>
/// The node of the feature sets of gView ADR 0006, which became the record sets of Pipe (gview-pipe ADR 0049). It keeps
/// its id so that stored workflows still run, and does what the Record Set node does with the geometry as <c>wkb</c>;
/// new workflows use Record Set.
/// </summary>
[PipeNode("7e3c9a51-6d2f-4b8e-a0c4-2f9b1d7e5a38", "Feature Set",
    Category = "GIS", Obsolete = true,
    Description = "Replaced by the Record Set node of gView.Pipe: caches a record set, or turns sets into GeoJSON items and back.")]
public sealed class FeatureSetNode : IPipeNode<FeatureSetParameters>
{
    public async Task<PipeNodeResult> ExecuteAsync(IPipeNodeContext context, CancellationToken cancellationToken)
    {
        var parameters = context.GetParameters<FeatureSetParameters>();
        var input = GisFeatureSets.Input(context);
        var placement = parameters.KeepIn == GisFeatureSetKeepIn.Memory ? PipeBinaryPlacement.Memory : PipeBinaryPlacement.File;

        switch (parameters.Operation)
        {
            case GisFeatureSetOperation.Cache:
                {
                    if (!input.IsSets)
                    {
                        throw new PipeException("Cache needs record sets, e.g. of Read Features with Output Record set; for items use From items");
                    }
                    var sets = GisFeatureSets.Sets(context);
                    await using var writer = await sets.CreateAsync(context, input.Items, placement, cancellationToken);
                    await foreach (var record in sets.ReadAsync(context, input.Items, cancellationToken))
                    {
                        writer.Add(record);
                    }
                    context.Logger.LogInformation("{Count:N0} records cached in the {Place}", writer.Count, parameters.KeepIn == GisFeatureSetKeepIn.Memory ? "memory" : "temp folder");
                    return PipeNodeResult.FromMain([await writer.CompleteAsync(cancellationToken)]);
                }

            case GisFeatureSetOperation.ToItems:
                {
                    if (!input.IsSets)
                    {
                        return PipeNodeResult.FromMain(input.Items.Take(parameters.Limit > 0 ? parameters.Limit : int.MaxValue).Select(i => i.Clone()));
                    }
                    var sets = GisFeatureSets.Sets(context);
                    var items = new List<PipeItem>();
                    await foreach (var record in sets.ReadAsync(context, input.Items, cancellationToken))
                    {
                        items.Add(sets.ToItem(record));
                        if (parameters.Limit > 0 && items.Count >= parameters.Limit)
                        {
                            break;
                        }
                    }
                    return PipeNodeResult.FromMain(items);
                }

            case GisFeatureSetOperation.FromItems:
                {
                    if (input.IsSets)
                    {
                        throw new PipeException("The input is already a record set; use Cache to keep it");
                    }
                    await using var writer = await GisFeatureSets.CreateAsync(context, placement, cancellationToken);
                    foreach (var item in input.Items)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        writer.Add(GisFeature.FromItem(item, null, useGeometry: false));
                    }
                    return PipeNodeResult.FromMain([await writer.CompleteAsync(cancellationToken)]);
                }

            default:
                throw new PipeException($"Unknown operation {parameters.Operation}");
        }
    }
}

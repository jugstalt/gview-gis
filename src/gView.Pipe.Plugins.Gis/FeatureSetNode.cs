using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Plugins.Gis.FeatureSets;
using Microsoft.Extensions.Logging;
using System.ComponentModel.DataAnnotations;

namespace gView.Pipe.Plugins.Gis;

public enum GisFeatureSetOperation
{
    [PipeEnumValue("Reads the features once and keeps them for this run, so the nodes behind read from there instead of the data source each, e.g. before two Write Features")]
    Cache,

    [PipeEnumValue("Turns the features into GeoJSON items, e.g. for If, Set or Code; use Limit to look at the first ones", Label = "To items")]
    ToItems,

    [PipeEnumValue("Turns GeoJSON items into a feature set, e.g. to keep them on disk instead of in memory", Label = "From items")]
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
    [PipeParameter(Label = "Operation", Order = 1, Expressions = false, Description = "What to do with the feature sets or items of the input")]
    public GisFeatureSetOperation Operation { get; set; } = GisFeatureSetOperation.Cache;

    [PipeParameter(Label = "Keep in", Order = 2, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["cache", "fromItems"],
        Description = "Where the features of the new set are kept until the run ends")]
    public GisFeatureSetKeepIn KeepIn { get; set; } = GisFeatureSetKeepIn.TempFolder;

    [PipeParameter(Label = "Limit", Order = 3, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["toItems"],
        Description = "At most this many items, e.g. 100 to look at the first features; 0 turns all of them into items")]
    [Range(0, int.MaxValue)]
    public int Limit { get; set; }
}

[PipeNode("7e3c9a51-6d2f-4b8e-a0c4-2f9b1d7e5a38", "Feature Set",
    Category = "GIS",
    Description = "Feature sets stand for many features without making them items: caches a set read on demand, "
                  + "or turns sets into GeoJSON items and back. The GIS nodes take sets as well as items.")]
[PipeNodeExamples]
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
                if (!input.IsSets)
                {
                    throw new PipeException("Cache needs feature sets, e.g. of Read Features with Output Feature set; for items use From items");
                }
                await using (var writer = await GisFeatureSets.CreateAsync(context, placement, cancellationToken))
                {
                    var progress = new GisProgress(context, "cached").CountInBackground(input.Items, cancellationToken);
                    await foreach (var feature in input.RawFeaturesAsync(cancellationToken: cancellationToken))
                    {
                        progress.Step();
                        writer.Add(feature);
                    }
                    progress.Done();
                    context.Logger.LogInformation("{Count:N0} features cached in the {Place}", writer.Count, parameters.KeepIn == GisFeatureSetKeepIn.Memory ? "memory" : "temp folder");
                    return PipeNodeResult.FromMain([await writer.CompleteAsync(cancellationToken)]);
                }

            case GisFeatureSetOperation.ToItems:
                if (!input.IsSets)
                {
                    return PipeNodeResult.FromMain(input.Items.Take(parameters.Limit > 0 ? parameters.Limit : int.MaxValue).Select(i => i.Clone()));
                }
                var items = new List<PipeItem>();
                await foreach (var feature in input.RawFeaturesAsync(cancellationToken: cancellationToken))
                {
                    items.Add(feature.ToItem(withGeometry: true));
                    if (parameters.Limit > 0 && items.Count >= parameters.Limit)
                    {
                        break;
                    }
                }
                return PipeNodeResult.FromMain(items);

            case GisFeatureSetOperation.FromItems:
                if (input.IsSets)
                {
                    throw new PipeException("The input is already a feature set; use Cache to keep it");
                }
                await using (var writer = await GisFeatureSets.CreateAsync(context, placement, cancellationToken))
                {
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

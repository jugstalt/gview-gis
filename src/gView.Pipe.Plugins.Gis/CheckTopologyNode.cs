using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Plugins.Gis.FeatureSets;
using Microsoft.Extensions.Logging;
using SpatialNET;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

public sealed class CheckTopologyParameters
{
    [PipeParameter(Label = "Overlaps", Order = 1, Expressions = false,
        Description = "Polygons: areas covered by more than one polygon, e.g. two parcels that overlap by a few square metres")]
    public bool Overlaps { get; set; }

    [PipeParameter(Label = "Gaps", Order = 2, Expressions = false,
        Description = "Polygons: areas enclosed by the polygons but covered by none, e.g. a sliver between two zones; a hole no polygon fills counts too")]
    public bool Gaps { get; set; }

    [PipeParameter(Label = "Dangles", Order = 3, Expressions = false,
        Description = "Lines: ends that touch no other line and no feature of End points, e.g. a cable that ends nowhere")]
    public bool Dangles { get; set; }

    [PipeParameter(Label = "Undershoots", Order = 4, Expressions = false,
        Description = "Lines: dangles that stop within Tolerance of another line, e.g. a main 3 cm short of the main it should meet")]
    public bool Undershoots { get; set; }

    [PipeParameter(Label = "Overshoots", Order = 5, Expressions = false,
        Description = "Lines: ends that run less than Tolerance past the last line they cross, e.g. a boundary drawn 5 cm too far")]
    public bool Overshoots { get; set; }

    [PipeParameter(Label = "Missing nodes", Order = 6, Expressions = false,
        Description = "Lines: lines that cross, or a line that ends on another one, without a vertex of both there, e.g. before Node lines and Network Trace")]
    public bool MissingNodes { get; set; }

    [PipeParameter(Label = "Overlapping lines", Order = 7, Expressions = false,
        Description = "Lines: parts that two lines share, e.g. a cable digitized twice along a stretch")]
    public bool OverlappingLines { get; set; }

    [PipeParameter(Label = "Pseudo nodes", Order = 8, Expressions = false,
        Description = "Lines: a point where exactly two line ends meet and nothing else, so the two lines could be one; a feature of End points there explains the split")]
    public bool PseudoNodes { get; set; }

    [PipeParameter(Label = "Duplicates", Order = 9, Expressions = false,
        Description = "All: features with an equal geometry, e.g. a parcel delivered twice; with Tolerance after rounding the coordinates to it")]
    public bool Duplicates { get; set; }

    [PipeParameter(Label = "Tolerance", Order = 10, Expressions = false, Placeholder = "0.05",
        Description = "In units of the srs, e.g. 0.05 for 5 cm: how far an undershoot may stop short or an overshoot run on, how near an end point excuses a dangle, the grid of Duplicates. Needs a projected srs")]
    [Range(0, double.MaxValue)]
    public double Tolerance { get; set; }

    [PipeParameter(Label = "Min area", Order = 11, Expressions = false, Advanced = true, Placeholder = "0.01",
        Description = "Overlaps and gaps smaller than this are ignored, in square units of the srs, e.g. 0.01 for rounding noise; 0 reports all")]
    [Range(0, double.MaxValue)]
    public double MinArea { get; set; }

    [PipeParameter(Label = "Grid size", Order = 12, Expressions = false, Advanced = true, Placeholder = "0.001",
        Description = "Grid the borders of polygons are noded on for Overlaps and Gaps, e.g. 0.001 for millimetres; empty lets SpatialNET choose")]
    [Range(0, double.MaxValue)]
    public double? GridSize { get; set; }

    [PipeParameter(Label = "Issues property", Order = 13, Expressions = false, Advanced = true, Placeholder = "topology_issues",
        Description = "Property of the features on Invalid that lists the rules they break, e.g. [\"Overlaps\", \"Dangles\"]; empty is topology_issues")]
    public string IssuesProperty { get; set; } = "topology_issues";

    [PipeParameter(Label = "Max issues", Order = 14, Expressions = false, Advanced = true,
        Description = "The node fails when it finds more issues, e.g. on data broken through and through; check a smaller area or fewer rules")]
    [Range(1, int.MaxValue)]
    public int MaxIssues { get; set; } = 100_000;
}

/// <summary>Checks the features of one input against each other (ADR 0014); finds, never repairs.</summary>
[PipeNode("5e1c9a73-28f4-4d0b-a6e2-9b47d3c81f05", "Check Topology",
    Category = "GIS",
    Description = "Checks the features of one input against each other: overlaps and gaps of polygons, dangles, undershoots, overshoots, "
                  + "missing nodes, overlapping lines and pseudo nodes of lines, duplicates. Valid and Invalid features, and one item per issue "
                  + "for an error layer. Repairing is Snap, Node lines and Make valid.",
    Inputs = new[] { PipePorts.Main, EndPointsPort },
    Outputs = new[] { ValidPort, InvalidPort, IssuesPort })]
[PipeNodeExamples]
public sealed class CheckTopologyNode : IPipeNode<CheckTopologyParameters>, IPipeDynamicPorts
{
    public const string EndPointsPort = "endPoints";
    public const string ValidPort = "valid";
    public const string InvalidPort = "invalid";
    public const string IssuesPort = "issues";

    public IReadOnlyList<PipePort> GetInputs(JsonObject parameters) => [new PipePort(PipePorts.Main), new PipePort(EndPointsPort, "End points")];

    public IReadOnlyList<PipePort> GetOutputs(JsonObject parameters)
        => [new PipePort(ValidPort, "Valid"), new PipePort(InvalidPort, "Invalid"), new PipePort(IssuesPort, "Issues")];

    public async Task<PipeNodeResult> ExecuteAsync(IPipeNodeContext context, CancellationToken cancellationToken)
    {
        var parameters = context.GetParameters<CheckTopologyParameters>();
        var options = new GisTopology.Options
        {
            Overlaps = parameters.Overlaps, Gaps = parameters.Gaps, Dangles = parameters.Dangles, Undershoots = parameters.Undershoots,
            Overshoots = parameters.Overshoots, MissingNodes = parameters.MissingNodes, OverlappingLines = parameters.OverlappingLines,
            PseudoNodes = parameters.PseudoNodes, Duplicates = parameters.Duplicates, Tolerance = parameters.Tolerance, MinArea = parameters.MinArea,
            GridSize = parameters.GridSize is > 0 ? parameters.GridSize : null, MaxIssues = parameters.MaxIssues
        };
        if (!(options.Overlaps || options.Gaps || options.Dangles || options.Undershoots || options.Overshoots || options.MissingNodes
              || options.OverlappingLines || options.PseudoNodes || options.Duplicates))
        {
            throw new PipeException("Switch on at least one rule, e.g. Overlaps");
        }
        if ((options.Undershoots || options.Overshoots) && options.Tolerance <= 0)
        {
            throw new PipeException("Undershoots and Overshoots need a Tolerance, e.g. 0.05");
        }

        // all features in memory: every rule needs the others and an index
        var input = GisFeatureSets.Input(context);
        var features = new List<(PipeItem Item, IGeometry2D? Geometry)>();
        var progress = new GisProgress(context, "read").CountInBackground(input.Items, cancellationToken);
        if (input.IsSets)
        {
            await foreach (var (item, geometry) in input.FeaturesAsync(cancellationToken: cancellationToken))
            {
                progress.Step();
                features.Add((item, geometry));
            }
        }
        else
        {
            features.AddRange(input.Items.Select(item => (item, GisSpatial.Geometry(item))));
        }
        var endPoints = new List<IGeometry2D>();
        var endPointInput = GisFeatureSets.Input(context, EndPointsPort);
        if (endPointInput.IsSets)
        {
            await foreach (var (_, geometry) in endPointInput.FeaturesAsync(cancellationToken: cancellationToken))
            {
                if (geometry is not null)
                {
                    endPoints.Add(geometry);
                }
            }
        }
        else
        {
            endPoints.AddRange(endPointInput.Items.Select(GisSpatial.Geometry).OfType<IGeometry2D>());
        }
        progress.Done();

        var srs = input.IsSets ? GisFeatureSets.CommonSrs(input.Items) : GisSpatial.CommonSrs(input.Items);
        if (options.Tolerance > 0)
        {
            GisSpatial.RequireProjected(srs, "Tolerance");
        }

        progress.Phase($"Checking {features.Count:N0} features");
        List<GisTopology.Issue> issues;
        try
        {
            issues = await Task.Run(() => GisTopology.Check(features.Select(f => f.Geometry).ToList(), endPoints, options, GisSpatial.Factory, cancellationToken),
                cancellationToken);
        }
        catch (GisTopology.TooManyIssuesException ex)
        {
            throw new PipeException($"More than {ex.Count:N0} topology issues (Max issues): check a smaller area or fewer rules");
        }
        context.Logger.LogInformation("Check Topology: {Issues:N0} issue(s) in {Features:N0} feature(s)", issues.Count, features.Count);

        var rules = new Dictionary<int, SortedSet<int>>();
        foreach (var issue in issues)
        {
            foreach (var feature in issue.Features)
            {
                if (!rules.TryGetValue(feature, out var set))
                {
                    rules[feature] = set = new SortedSet<int>();
                }
                set.Add(Array.IndexOf(GisTopology.RuleOrder, issue.Rule));
            }
        }
        var property = string.IsNullOrWhiteSpace(parameters.IssuesProperty) ? "topology_issues" : parameters.IssuesProperty.Trim();

        PipeItem Invalid(int index)
        {
            var item = features[index].Item.Clone();
            var properties = item.Json["properties"] as JsonObject ?? new JsonObject();
            item.Json["properties"] = properties;
            properties[property] = new JsonArray(rules[index].Select(r => (JsonNode)GisTopology.RuleOrder[r]).ToArray());
            return item;
        }
        PipeItem IssueItem(GisTopology.Issue issue)
        {
            var properties = new JsonObject
            {
                ["rule"] = issue.Rule,
                ["ids"] = new JsonArray(issue.Features.Select(f => features[f].Item.Json["id"]?.DeepClone() ?? JsonValue.Create(f + 1)).ToArray())
            };
            switch (issue.Geometry)
            {
                case IPolygon2D polygon:
                    properties["area"] = polygon.Area();
                    break;
                case IPolyline2D line:
                    properties["length"] = line.Length();
                    break;
            }
            return GisSpatial.Feature(issue.Geometry, properties, srs);
        }

        if (!input.IsSets)
        {
            var valid = new List<PipeItem>();
            var invalid = new List<PipeItem>();
            for (var i = 0; i < features.Count; i++)
            {
                if (rules.ContainsKey(i))
                {
                    invalid.Add(Invalid(i));
                }
                else
                {
                    valid.Add(features[i].Item);
                }
            }
            return PipeNodeResult.FromPorts((ValidPort, valid), (InvalidPort, invalid), (IssuesPort, issues.Select(IssueItem)));
        }

        // sets in, sets out
        await using var ports = new GisSetPorts(context);
        for (var i = 0; i < features.Count; i++)
        {
            var port = rules.ContainsKey(i) ? InvalidPort : ValidPort;
            var item = port == InvalidPort ? Invalid(i) : features[i].Item;
            await ports.AddAsync(port, GisFeature.FromItem(item, features[i].Geometry, useGeometry: true), cancellationToken);
        }
        foreach (var issue in issues)
        {
            var item = IssueItem(issue);
            await ports.AddAsync(IssuesPort, GisFeature.FromItem(item, issue.Geometry, useGeometry: true), cancellationToken);
        }
        return await ports.CompleteAsync(cancellationToken);
    }
}

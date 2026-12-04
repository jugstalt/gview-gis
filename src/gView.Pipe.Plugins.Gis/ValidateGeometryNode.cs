using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Plugins.Gis.FeatureSets;
using SpatialNET;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

public sealed class ValidateGeometryParameters
{
    [PipeParameter(Label = "Reason property", Order = 1, Expressions = false, Placeholder = "invalid_reason",
        Description = "Property of invalid items that gets what is wrong and where, e.g. SelfIntersection at 512301.2 5401200.7; empty is invalid_reason")]
    public string ReasonProperty { get; set; } = "invalid_reason";

    [PipeParameter(Label = "Require geometry", Order = 2, Expressions = false,
        Description = "An item without geometry is invalid with the reason NoGeometry, e.g. a parcel whose shape got lost; off lets it pass as valid")]
    public bool RequireGeometry { get; set; } = true;

    [PipeParameter(Label = "Issue points", Order = 3, Expressions = false,
        Description = "Every issue becomes an item of its own: a point where it is, with the properties of the item, e.g. for an error layer on a map; off outputs the invalid item once")]
    public bool IssuePoints { get; set; }

    [PipeParameter(Label = "Duplicate vertices", Order = 4, Expressions = false, Advanced = true,
        Description = "Two equal vertices in a row count as an issue (DuplicateVertex), which the geometry rules allow, e.g. for data from CAD")]
    public bool DuplicateVertices { get; set; }

    [PipeParameter(Label = "Min segment length", Order = 5, Expressions = false, Advanced = true,
        Description = "Segments shorter than this count as an issue (ShortSegment), in units of the srs, e.g. 0.01; 0 doesn't check. Needs a projected srs")]
    [Range(0, double.MaxValue)]
    public double MinSegmentLength { get; set; }
}

/// <summary>Sorts items into valid and invalid geometries with the reasons and their places (ADR 0009).</summary>
[PipeNode("87a11fa6-afe9-4cc2-be70-1de322299397", "Validate Geometry",
    Category = "GIS",
    Description = "Checks the geometry of each item by the rules of SpatialNET and sends it to Valid or Invalid, with what is wrong and where, "
                  + "e.g. self-intersecting parcels for an error report. Repairing is Make valid of the Geometry node.",
    Outputs = new[] { ValidPort, InvalidPort })]
[PipeNodeExamples]
public sealed class ValidateGeometryNode : IPipeNode<ValidateGeometryParameters>, IPipeDynamicPorts
{
    public const string ValidPort = "valid";
    public const string InvalidPort = "invalid";

    public const string NoGeometry = "NoGeometry";
    public const string DuplicateVertex = "DuplicateVertex";
    public const string ShortSegment = "ShortSegment";

    /// <summary>One finding: its kind and where; no location for a missing geometry.</summary>
    private readonly record struct Issue(string Kind, Coordinate? Location);

    public IReadOnlyList<PipePort> GetInputs(JsonObject parameters) => [new PipePort(PipePorts.Main)];

    public IReadOnlyList<PipePort> GetOutputs(JsonObject parameters) => [new PipePort(ValidPort, "Valid"), new PipePort(InvalidPort, "Invalid")];

    public async Task<PipeNodeResult> ExecuteAsync(IPipeNodeContext context, CancellationToken cancellationToken)
    {
        var parameters = context.GetParameters<ValidateGeometryParameters>();
        var input = GisFeatureSets.Input(context);
        if (input.IsSets)
        {
            return await ExecuteOnSetsAsync(context, input, parameters, cancellationToken);
        }

        var valid = new List<PipeItem>();
        var invalid = new List<PipeItem>();
        foreach (var item in input.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var geometry = GisSpatial.Geometry(item);
            var issues = Check(geometry, GisSpatial.Srs(item), parameters);
            if (issues.Count == 0)
            {
                valid.Add(item);
                continue;
            }
            foreach (var (result, point) in Invalid(item, issues, parameters))
            {
                if (point is not null)
                {
                    result.Json["geometry"] = GisSpatial.ToJson(point);
                }
                invalid.Add(result);
            }
        }

        return PipeNodeResult.FromPorts((ValidPort, valid), (InvalidPort, invalid));
    }

    static private async Task<PipeNodeResult> ExecuteOnSetsAsync(IPipeNodeContext context, GisInput input, ValidateGeometryParameters parameters, CancellationToken cancellationToken)
    {
        var progress = new GisProgress(context, "checked").CountInBackground(input.Items, cancellationToken);
        await using var ports = new GisSetPorts(context);
        await foreach (var feature in input.RawFeaturesAsync(cancellationToken: cancellationToken))
        {
            progress.Step();
            var geometry = feature.Geometry();
            var issues = Check(geometry, feature.Srs, parameters);
            if (issues.Count == 0)
            {
                await ports.AddAsync(ValidPort, feature, cancellationToken);
                continue;
            }
            foreach (var (result, point) in Invalid(feature.ToItem(withGeometry: false), issues, parameters))
            {
                await ports.AddAsync(InvalidPort, GisFeature.FromItem(result, point ?? geometry, useGeometry: true), cancellationToken);
            }
        }
        progress.Done();
        return await ports.CompleteAsync(cancellationToken);
    }

    /// <summary>The invalid item with the reasons, or one item per issue with the point where it is.</summary>
    static private IEnumerable<(PipeItem Item, IGeometry2D? Point)> Invalid(PipeItem item, IReadOnlyList<Issue> issues, ValidateGeometryParameters parameters)
    {
        var property = string.IsNullOrWhiteSpace(parameters.ReasonProperty) ? "invalid_reason" : parameters.ReasonProperty.Trim();
        if (!parameters.IssuePoints)
        {
            yield return (WithReason(item, property, string.Join("; ", issues.Select(Text))), null);
            yield break;
        }
        foreach (var issue in issues)
        {
            yield return (WithReason(item, property, Text(issue)), issue.Location is { } location ? GisSpatial.Point(location) : null);
        }
    }

    static private PipeItem WithReason(PipeItem item, string property, string reason)
    {
        var result = item.Clone();
        var properties = result.Json["properties"] as JsonObject ?? new JsonObject();
        result.Json["properties"] = properties;
        properties[property] = reason;
        return result;
    }

    static private string Text(Issue issue)
        => issue.Location is { } at
            ? $"{issue.Kind} at {at.X.ToString("R", CultureInfo.InvariantCulture)} {at.Y.ToString("R", CultureInfo.InvariantCulture)}"
            : issue.Kind;

    static private List<Issue> Check(IGeometry2D? geometry, int? srs, ValidateGeometryParameters parameters)
    {
        var issues = new List<Issue>();
        if (geometry is null)
        {
            if (parameters.RequireGeometry)
            {
                issues.Add(new Issue(NoGeometry, null));
            }
            return issues;
        }

        try
        {
            issues.AddRange(geometry.Validate().Issues.Select(i => new Issue(i.Kind.ToString(), i.Location)));
        }
        catch (NotSupportedException ex)
        {
            throw new PipeException($"The geometry can't be checked: {ex.Message}");
        }

        if (parameters.DuplicateVertices || parameters.MinSegmentLength > 0)
        {
            if (parameters.MinSegmentLength > 0)
            {
                GisSpatial.RequireProjected(srs, "Min segment length");
            }
            Vertex? previous = null;
            foreach (var vertex in Segments(geometry))
            {
                if (previous is { } p && p.Part == vertex.Part)
                {
                    var length = Math.Sqrt(Math.Pow(vertex.Coordinate.X - p.Coordinate.X, 2) + Math.Pow(vertex.Coordinate.Y - p.Coordinate.Y, 2));
                    if (length == 0)
                    {
                        if (parameters.DuplicateVertices)
                        {
                            issues.Add(new Issue(DuplicateVertex, vertex.Coordinate));
                        }
                    }
                    else if (length < parameters.MinSegmentLength)
                    {
                        issues.Add(new Issue(ShortSegment, vertex.Coordinate));
                    }
                }
                previous = vertex;
            }
        }
        return issues;
    }

    private readonly record struct Vertex(Coordinate Coordinate, int Part);

    /// <summary>The vertices of paths and rings as stored, closing points included, so the closing segment is checked too.</summary>
    static private IEnumerable<Vertex> Segments(IGeometry2D geometry)
    {
        IEnumerable<IPointCollection2D> parts = geometry switch
        {
            IPolygon2D polygon => Enumerable.Range(0, polygon.RingCount).Select(i => (IPointCollection2D)polygon[i]),
            IPolyline2D polyline => Enumerable.Range(0, polyline.PathCount).Select(i => (IPointCollection2D)polyline[i]),
            _ => []
        };
        var number = 0;
        foreach (var part in parts)
        {
            number++;
            for (var i = 0; i < part.PointCount; i++)
            {
                yield return new Vertex(new Coordinate(part[i].X, part[i].Y), number);
            }
        }
    }
}

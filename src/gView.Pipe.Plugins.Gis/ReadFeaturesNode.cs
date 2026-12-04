using gView.Framework.Core.Data;
using gView.Framework.Core.Data.Cursors;
using gView.Framework.Core.Data.Filters;
using gView.Framework.Core.Geometry;
using gView.Framework.Data.Filters;
using gView.Framework.Geometry;
using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Plugins.Gis.FeatureSets;
using Microsoft.Extensions.Logging;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

public enum GisSpatialFilter
{
    [PipeEnumValue("No spatial filter: all features that match the other filters")]
    None,

    [PipeEnumValue("Features that touch or cross the filter geometry, e.g. the lines in a district")]
    Intersects,

    [PipeEnumValue("Features whose bounding box touches the filter geometry's; fast, but not exact", Label = "Envelope intersects")]
    EnvelopeIntersects,

    [PipeEnumValue("Features completely inside the filter geometry")]
    Within,

    [PipeEnumValue("Features that completely contain the filter geometry, e.g. the parcel a point lies in")]
    Contains
}

public enum GisReadOutput
{
    [PipeEnumValue("One item per feature")]
    Features,

    [PipeEnumValue("One item per distinct combination of the values of Fields, without geometry, e.g. a list of the feeders", Label = "Distinct values")]
    DistinctValues,

    [PipeEnumValue("One item with the number of matching features")]
    Count,

    [PipeEnumValue("One item that stands for the features, read now into the temp folder of the run; the nodes behind read them one by one, e.g. millions of parcels for If and a dissolve", Label = "Record set")]
    RecordSet,

    [PipeEnumValue("One item that stands for the features; every node that takes it reads them from the data source when it runs, e.g. for a single dissolve; not for a file, which is gone when the node ends", Label = "Record set (read on demand)")]
    RecordSetOnDemand
}

public sealed class ReadFeaturesParameters
{
    [PipeParameter(Label = "Source", Order = 0, Expressions = false,
        Description = "Where the features come from: a credential, or a file attached to each input item, e.g. a zipped shape file from a mail")]
    public GisSource Source { get; set; } = GisSource.Credential;

    [PipeCredential(GisDatasourceCredential.TypeId)]
    [PipeParameter(Label = "Data source", Order = 1, Expressions = false, ShowWhen = nameof(Source), ShowWhenValues = ["credential"],
        Description = "gView Datasource credential, e.g. the PostGIS database of the grid")]
    public string? CredentialId { get; set; }

    [PipeParameter(Label = "Attachment", Order = 1, Expressions = false, ShowWhen = nameof(Source), ShowWhenValues = ["file"],
        Description = "Attachment of the input item that holds the file, e.g. data; .gpkg, .fdb, .zip with shape files, .geojson, .gml, .kml/.kmz or .dxf")]
    public string Attachment { get; set; } = GisFiles.DefaultAttachment;

    [PipeParameter(Label = "Format", Order = 1, Expressions = false, Advanced = true, ShowWhen = nameof(Source), ShowWhenValues = ["file"],
        Description = "Format of the file when its name doesn't tell, e.g. GeoPackage for a file named export.bin; Auto goes by the extension")]
    public GisFileFormat Format { get; set; } = GisFileFormat.Auto;

    [PipeParameter(Label = "File SRS", Order = 1, Expressions = false, Advanced = true, ShowWhen = nameof(Source), ShowWhenValues = ["file"],
        Description = "EPSG code of a file that has none, e.g. 31256 for a DXF or a GML without srsName; 0 means as the file says")]
    public int FileSrs { get; set; }

    [PipeOptions(Refreshable = true, AllowCustomValue = true), PipeParameter(Label = "Feature class", Order = 2, Expressions = false,
        Description = "Feature class (table) to read, one of the data source; for a file with one feature class it may stay empty")]
    public string FeatureClass { get; set; } = "";

    [PipeParameter(Label = "Where", Order = 3, Code = true, CodeLanguage = "sql",
        Description = "Fixed filter in the SQL dialect of the source, e.g. status = 'active'; not evaluated, so it holds no {{ }}. Values of items go into Match field")]
    public string Where { get; set; } = "";

    [PipeParameter(Label = "Match field", Order = 4, Expressions = false,
        Description = "Only features whose field has the value of Match value, e.g. station_id")]
    public string MatchField { get; set; } = "";

    [PipeParameter(Label = "Match value", Order = 5,
        Description = "Value Match field must have, e.g. {{ $json.properties.id }}; a number or text, never inserted as SQL")]
    public JsonNode? MatchValue { get; set; }

    [PipeParameter(Label = "Spatial filter", Order = 6, Expressions = false, Description = "How the features relate to the filter geometry")]
    public GisSpatialFilter SpatialFilter { get; set; } = GisSpatialFilter.None;

    [PipeParameter(Label = "Filter geometry", Order = 7, ShowWhen = nameof(SpatialFilter), ShowWhenValues = ["intersects", "envelopeIntersects", "within", "contains"],
        Description = "A GeoJSON geometry or feature, e.g. {{ $json.geometry }}, or a bounding box [minx, miny, maxx, maxy]")]
    public JsonNode? FilterGeometry { get; set; }

    [PipeParameter(Label = "Filter geometry SRS", Order = 8, ShowWhen = nameof(SpatialFilter), ShowWhenValues = ["intersects", "envelopeIntersects", "within", "contains"],
        Description = "EPSG code of the filter geometry, e.g. {{ $json.srs }}; empty means that of the feature class")]
    public JsonNode? FilterSrs { get; set; }

    [PipeParameter(Label = "Output", Order = 9, Expressions = false, Description = "Features, their distinct values, their number, or a record set: one item for millions of features that the nodes behind read one by one")]
    public GisReadOutput Output { get; set; } = GisReadOutput.Features;

    [PipeParameter(Label = "Fields", Order = 10, Expressions = false, ShowWhen = nameof(Output), ShowWhenValues = ["features", "recordSet", "recordSetOnDemand", "distinctValues"],
        Description = "Comma-separated fields to read, e.g. id, name, voltage; empty reads all. With distinct values the fields that make the values, e.g. feeder")]
    public string Fields { get; set; } = "";

    [PipeParameter(Label = "Order by", Order = 11, Expressions = false, ShowWhen = nameof(Output), ShowWhenValues = ["features", "recordSet", "recordSetOnDemand", "distinctValues"],
        Description = "Comma-separated fields, each with asc or desc, e.g. voltage desc, line_id; not every data source sorts")]
    public string OrderBy { get; set; } = "";

    [PipeParameter(Label = "Offset", Order = 12, Expressions = false, Advanced = true, ShowWhen = nameof(Output), ShowWhenValues = ["features", "recordSet", "recordSetOnDemand"],
        Description = "Skips this many features, e.g. with Limit and Order by to read page by page; not every data source supports it")]
    [Range(0, int.MaxValue)]
    public int Offset { get; set; }

    [PipeParameter(Label = "Target SRS", Order = 13, Expressions = false, ShowWhen = nameof(Output), ShowWhenValues = ["features", "recordSet", "recordSetOnDemand"],
        Description = "EPSG code to project the geometries into, e.g. 4326; 0 keeps the coordinate system of the source")]
    public int TargetSrs { get; set; }

    [PipeParameter(Label = "Limit", Order = 14, Expressions = false, Advanced = true, Description = "At most this many features (or distinct values) per input item; 0 reads all")]
    [Range(0, int.MaxValue)]
    public int Limit { get; set; }

    [PipeParameter(Label = "Read geometry", Order = 15, Expressions = false, Advanced = true, ShowWhen = nameof(Output), ShowWhenValues = ["features", "recordSet", "recordSetOnDemand"],
        Description = "Off reads only the attributes, e.g. for a list of ids")]
    public bool ReadGeometry { get; set; } = true;
}

[PipeNode("c3a5e7f1-2b4d-4c6e-8a0f-1d3b5c7e9f21", "Read Features",
    Category = "GIS", Version = 2,
    Description = "Reads features of a gView data source (PostGIS, SDE, shape files, …) or of a file attached to the item "
                  + "(GeoPackage, zipped shape files, GeoJSON, GML, KML/KMZ, DXF) as GeoJSON items, once per input item. "
                  + "Filters by a fixed where clause, a field value and a geometry.")]
[PipeNodeExamples]
public sealed class ReadFeaturesNode : IPipeNode<ReadFeaturesParameters>, IPipeParameterOptions, IPipeNodeTitle, IPipeNodeMigration
{
    /// <summary>Version 2: the feature sets of gView became record sets of Pipe (gview-pipe ADR 0049), read on demand as before.</summary>
    public JsonObject MigrateParameters(int fromVersion, JsonObject parameters)
    {
        if (fromVersion < 2 && parameters["output"]?.ToString() == "featureSet")
        {
            parameters["output"] = "recordSetOnDemand";
        }
        return parameters;
    }

    // e.g. "lv_lines (Read)"
    public string? GetTitle(JsonObject parameters) => GisNodeTitles.Of(parameters, "featureClass", "Read");

    private readonly IServiceProvider? _services;

    public ReadFeaturesNode() { }

    /// <summary>The services let the editor list the feature classes of the selected data source.</summary>
    public ReadFeaturesNode(IServiceProvider services) { _services = services; }

    public Task<IReadOnlyList<PipeParameterOption>> GetOptionsAsync(string parameter, JsonObject parameters, bool refresh, CancellationToken cancellationToken)
        => GisFeatureClassOptions.GetAsync(_services, parameter, parameters, "featureClass", "credentialId", cancellationToken);

    public async Task<PipeNodeResult> ExecuteAsync(IPipeNodeContext context, CancellationToken cancellationToken)
    {
        var items = context.GetInput();
        // the where clause is never evaluated: values of items only go through Match value
        var where = context.RawParameters["where"]?.GetValue<string>() ?? "";

        var first = context.GetParameters<ReadFeaturesParameters>(items.Count > 0 ? items[0] : null);
        var output = new List<PipeItem>();

        if (first.Source == GisSource.File)
        {
            // one file per input item, each opened in the temp folder of the node (ADR 0010)
            using var temp = new GisTempFolder(context.ExecutionId);
            for (var i = 0; i < items.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var parameters = i == 0 ? first : context.GetParameters<ReadFeaturesParameters>(items[i], i);
                if (parameters.Output == GisReadOutput.RecordSetOnDemand)
                {
                    throw new PipeException("A file can't be read on demand, it is gone when the node ends; choose Output Record set, which reads it now");
                }
                var file = await GisFiles.OpenAsync(context, items[i], parameters.Attachment, parameters.Format, temp, cancellationToken,
                    parameters.FileSrs > 0 ? parameters.FileSrs : null);
                using var dataset = await GisDatasets.OpenAsync(file);
                var featureClass = await GisFiles.FeatureClassAsync(dataset, parameters.FeatureClass);
                await ReadAsync(context, featureClass, parameters, where, output, fromFile: true, cancellationToken);
            }
            return PipeNodeResult.FromMain(output);
        }

        if (string.IsNullOrEmpty(first.CredentialId))
        {
            throw new PipeException("Select a data source");
        }
        var credential = await context.GetCredentialAsync<GisDatasourceCredential>(first.CredentialId, cancellationToken);

        using (var dataset = await GisDatasets.OpenAsync(credential))
        {
            for (var i = 0; i < Math.Max(items.Count, 1); i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var parameters = i == 0 ? first : context.GetParameters<ReadFeaturesParameters>(items[i], i);
                if (string.IsNullOrWhiteSpace(parameters.FeatureClass))
                {
                    throw new PipeException("Enter the feature class to read");
                }
                var featureClass = await GisDatasets.FeatureClassAsync(dataset, parameters.FeatureClass);
                await ReadAsync(context, featureClass, parameters, where, output, fromFile: false, cancellationToken);
            }
        }

        return PipeNodeResult.FromMain(output);
    }

    /// <summary>The output of one input item: features, distinct values, a count or a record set.</summary>
    static private async Task ReadAsync(IPipeNodeContext context, IFeatureClass featureClass, ReadFeaturesParameters parameters, string where,
        List<PipeItem> output, bool fromFile, CancellationToken cancellationToken)
    {
        if (parameters.Output is GisReadOutput.RecordSet or GisReadOutput.RecordSetOnDemand)
        {
            var setFilter = CreateFilter(featureClass, parameters, where);
            var setSrs = Project(setFilter, featureClass, parameters);
            if (fromFile)
            {
                output.Add(await ReadFileNowAsync(context, featureClass, setFilter, setSrs, cancellationToken));
                return;
            }
            // read on demand by the nodes that take the set (gview-pipe ADR 0049); the filter is checked now
            var set = GisFeatureSets.QueryItem(context, parameters, where, featureClass, setSrs);
            output.Add(parameters.Output == GisReadOutput.RecordSet ? await ReadNowAsync(context, set, cancellationToken) : set);
            return;
        }

        var filter = CreateFilter(featureClass, parameters, where);
        var srs = Project(filter, featureClass, parameters);

        var before = output.Count;
        var distinct = new HashSet<string>();
        var count = 0;
        using (var cursor = await featureClass.GetFeatures(filter))
        {
            IFeature? feature;
            while (cursor is not null && (feature = await cursor.NextFeature()) is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (parameters.Output == GisReadOutput.Count)
                {
                    count++;
                    continue;
                }

                var item = GisGeoJson.ToItem(feature, featureClass, srs);
                if (parameters.Output == GisReadOutput.DistinctValues)
                {
                    // only the values count: no id, no geometry
                    if (!distinct.Add(item["properties"]!.ToJsonString()))
                    {
                        continue;
                    }
                    item["id"] = null;
                    item["geometry"] = null;
                }

                output.Add(new PipeItem(item));
                if (parameters.Limit > 0 && output.Count - before >= parameters.Limit)
                {
                    break;
                }
            }
        }

        if (parameters.Output == GisReadOutput.Count)
        {
            output.Add(new PipeItem(new JsonObject { ["featureClass"] = featureClass.Name, ["count"] = count }));
            return;
        }
        context.Logger.LogInformation("{Count} feature(s) read from {FeatureClass}", output.Count - before, featureClass.Name);
    }

    /// <summary>Output Record set of a file: its features into a file set of the run now, before the temp folder goes.</summary>
    static private async Task<PipeItem> ReadFileNowAsync(IPipeNodeContext context, IFeatureClass featureClass, IQueryFilter filter, int? srs,
        CancellationToken cancellationToken)
    {
        await using var writer = await GisFeatureSets.CreateAsync(context, cancellationToken: cancellationToken);
        using (var cursor = await featureClass.GetFeatures(filter))
        {
            IFeature? feature;
            while (cursor is not null && (feature = await cursor.NextFeature()) is not null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.Add(GisFeature.FromGView(feature, featureClass, srs));
            }
        }
        context.Logger.LogInformation("{Count:N0} features read from {FeatureClass} into a record set", writer.Count, featureClass.Name);
        var set = await writer.CompleteAsync(cancellationToken);
        set.Json["featureClass"] = featureClass.Name;
        set.Json["srs"] ??= srs;
        return set;
    }

    /// <summary>Output Record set: the features read now into a file set of the run, with the schema and srs of the query.</summary>
    static private async Task<PipeItem> ReadNowAsync(IPipeNodeContext context, PipeItem query, CancellationToken cancellationToken)
    {
        var sets = GisFeatureSets.Sets(context);
        await using var writer = await sets.CreateAsync(context, [query], cancellationToken: cancellationToken);
        await foreach (var record in sets.ReadAsync(context, [query], cancellationToken))
        {
            writer.Add(record);
        }
        context.Logger.LogInformation("{Count:N0} features read from {FeatureClass} into a record set", writer.Count, query.Json["featureClass"]?.ToString());
        return await writer.CompleteAsync(cancellationToken);
    }

    /// <summary>Sets the Target SRS on the filter; the EPSG code of the features that come out.</summary>
    static internal int? Project(IQueryFilter filter, IFeatureClass featureClass, ReadFeaturesParameters parameters)
    {
        var sourceSrs = GisSpatialReferences.Epsg(featureClass);
        if (parameters.TargetSrs <= 0 || parameters.TargetSrs == sourceSrs)
        {
            return sourceSrs;
        }
        if (sourceSrs is null)
        {
            throw new PipeException($"The coordinate system of '{featureClass.Name}' is unknown; it can't be projected");
        }
        filter.SetFeatureSpatialReference(GisSpatialReferences.FromEpsg(parameters.TargetSrs), null);
        return parameters.TargetSrs;
    }

    static internal IQueryFilter CreateFilter(IFeatureClass featureClass, ReadFeaturesParameters parameters, string where)
    {
        IQueryFilter filter;
        if (parameters.SpatialFilter != GisSpatialFilter.None)
        {
            var geometry = ToFilterGeometry(parameters.FilterGeometry)
                ?? throw new PipeException("The spatial filter needs a filter geometry");
            filter = new SpatialFilter
            {
                Geometry = geometry,
                SpatialRelation = parameters.SpatialFilter switch
                {
                    GisSpatialFilter.EnvelopeIntersects => spatialRelation.SpatialRelationEnvelopeIntersects,
                    GisSpatialFilter.Within => spatialRelation.SpatialRelationWithin,
                    GisSpatialFilter.Contains => spatialRelation.SpatialRelationContains,
                    _ => spatialRelation.SpatialRelationIntersects
                },
                FilterSpatialReference = GisSpatialReferences.ToEpsg(parameters.FilterSrs) is { } filterSrs
                    ? GisSpatialReferences.FromEpsg(filterSrs)
                    : featureClass.SpatialReference
            };
        }
        else
        {
            filter = new QueryFilter();
        }

        var clauses = new List<string>();
        if (!string.IsNullOrWhiteSpace(where))
        {
            clauses.Add($"({where.Trim()})");
        }
        if (!string.IsNullOrWhiteSpace(parameters.MatchField))
        {
            clauses.Add($"{GisGeoJson.ToSqlField(featureClass, parameters.MatchField)} = {GisGeoJson.ToSqlLiteral(parameters.MatchValue)}");
        }
        filter.WhereClause = string.Join(" AND ", clauses);

        var fields = parameters.Fields.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parameters.Output == GisReadOutput.DistinctValues && fields.Length == 0)
        {
            throw new PipeException("Distinct values needs the fields to read in Fields");
        }
        if (parameters.Output == GisReadOutput.Count)
        {
            // the number is all that counts: no attributes, no geometry
            filter.SubFields = featureClass.IDFieldName;
            return filter;
        }
        var readGeometry = parameters.ReadGeometry && parameters.Output is GisReadOutput.Features or GisReadOutput.RecordSet or GisReadOutput.RecordSetOnDemand;
        if (fields.Length == 0)
        {
            filter.SubFields = "*";
        }
        else
        {
            filter.SubFields = string.Join(",", fields.Select(f => GisGeoJson.ToSqlField(featureClass, f)));
            if (!string.IsNullOrEmpty(featureClass.IDFieldName) && !filter.HasField(featureClass.IDFieldName))
            {
                filter.AddField(featureClass.IDFieldName);
            }
        }

        if (readGeometry && !string.IsNullOrEmpty(featureClass.ShapeFieldName) && fields.Length > 0)
        {
            filter.AddField(featureClass.ShapeFieldName);
        }
        else if (!readGeometry && fields.Length == 0)
        {
            // all fields but the geometry
            filter.SubFields = string.Join(",", featureClass.Fields.ToEnumerable()
                .Where(f => !f.name.Equals(featureClass.ShapeFieldName, StringComparison.OrdinalIgnoreCase))
                .Select(f => f.name));
        }

        if (!string.IsNullOrWhiteSpace(parameters.OrderBy))
        {
            filter.OrderBy = ToOrderBy(featureClass, parameters.OrderBy);
        }
        if (parameters.Offset > 0 && parameters.Output is GisReadOutput.Features or GisReadOutput.RecordSet or GisReadOutput.RecordSetOnDemand)
        {
            filter.BeginRecord = parameters.Offset + 1;   // one based
        }
        // a limit on distinct values is counted while reading: rows repeat values
        if (parameters.Limit > 0 && parameters.Output is GisReadOutput.Features or GisReadOutput.RecordSet or GisReadOutput.RecordSetOnDemand)
        {
            filter.Limit = parameters.Limit;
        }

        return filter;
    }

    /// <summary>"a desc, b" with fields of the feature class only; never raw SQL.</summary>
    static private string ToOrderBy(IFeatureClass featureClass, string orderBy)
        => string.Join(", ", orderBy.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(part =>
        {
            var words = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var direction = words.Length == 2 ? words[1].ToLowerInvariant() : "asc";
            if (words.Length is 0 or > 2 || direction is not ("asc" or "desc"))
            {
                throw new PipeException($"Order by '{part}' is not a field with asc or desc");
            }
            return $"{GisGeoJson.ToSqlField(featureClass, words[0])} {direction}";
        }));

    /// <summary>A GeoJSON geometry or feature, or a bounding box [minx, miny, maxx, maxy].</summary>
    static private IGeometry? ToFilterGeometry(JsonNode? node)
    {
        if (node is JsonArray bbox)
        {
            if (bbox.Count != 4 || bbox.Any(v => v is not JsonValue number || !number.TryGetValue<double>(out _)))
            {
                throw new PipeException("A bounding box needs four numbers: [minx, miny, maxx, maxy]");
            }
            var values = bbox.Select(v => v!.GetValue<double>()).ToArray();
            return new Envelope(values[0], values[1], values[2], values[3]);
        }
        return GisGeoJson.ToGeometry(node);
    }
}

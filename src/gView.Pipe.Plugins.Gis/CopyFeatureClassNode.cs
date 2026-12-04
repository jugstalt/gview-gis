using gView.Framework.Core.Data;
using gView.Framework.Core.Data.Cursors;
using gView.Framework.Core.FDB;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using gView.Framework.Geometry;
using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using Microsoft.Extensions.Logging;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

public enum GisCopyMode
{
    [PipeEnumValue("Creates the target feature class from the schema of the source and copies the features; stops when it exists")]
    Create,

    [PipeEnumValue("Adds the features to the existing target feature class; fields the target hasn't are left out")]
    Append,

    [PipeEnumValue("Deletes the target feature class with all its features if it exists, creates it anew and copies the features")]
    Replace
}

public sealed class CopyFeatureClassParameters
{
    [PipeParameter(Label = "Source", Order = 0, Expressions = false,
        Description = "Where the features come from: a credential, or a file attached to each input item, e.g. a zipped shape file from a mail")]
    public GisSource Source { get; set; } = GisSource.Credential;

    [PipeCredential(GisDatasourceCredential.TypeId)]
    [PipeParameter(Label = "Source data source", Order = 1, Expressions = false, ShowWhen = nameof(Source), ShowWhenValues = ["credential"],
        Description = "gView Datasource credential the features come from")]
    public string? SourceCredentialId { get; set; }

    [PipeParameter(Label = "Source attachment", Order = 1, Expressions = false, ShowWhen = nameof(Source), ShowWhenValues = ["file"],
        Description = "Attachment of the input item that holds the file, e.g. data; .gpkg, .fdb, .zip with shape files, .geojson, .gml, .kml/.kmz or .dxf")]
    public string SourceAttachment { get; set; } = GisFiles.DefaultAttachment;

    [PipeParameter(Label = "Source format", Order = 1, Expressions = false, Advanced = true, ShowWhen = nameof(Source), ShowWhenValues = ["file"],
        Description = "Format of the source file when its name doesn't tell, e.g. GeoPackage; Auto goes by the extension")]
    public GisFileFormat SourceFormat { get; set; } = GisFileFormat.Auto;

    [PipeParameter(Label = "Source file SRS", Order = 1, Expressions = false, Advanced = true, ShowWhen = nameof(Source), ShowWhenValues = ["file"],
        Description = "EPSG code of a source file that has none, e.g. 31256 for a DXF; 0 means as the file says")]
    public int SourceFileSrs { get; set; }

    [PipeOptions(Refreshable = true, AllowCustomValue = true), PipeParameter(Label = "Source feature class", Order = 2, Expressions = false,
        Description = "Feature class to copy, one of the source data source; for a file with one feature class it may stay empty")]
    public string SourceFeatureClass { get; set; } = "";

    [PipeParameter(Label = "Target", Order = 3, Expressions = false,
        Description = "Where the features go: a credential, or a new file attached to the output item, e.g. a GeoPackage from a zipped shape file")]
    public GisTarget Target { get; set; } = GisTarget.Credential;

    [PipeCredential(GisDatasourceCredential.TypeId)]
    [PipeParameter(Label = "Target data source", Order = 3, Expressions = false, ShowWhen = nameof(Target), ShowWhenValues = ["credential"],
        Description = "gView Datasource credential the features go to; may be the same")]
    public string? TargetCredentialId { get; set; }

    [PipeParameter(Label = "Target file name", Order = 3, ShowWhen = nameof(Target), ShowWhenValues = ["file"],
        Description = "Name of the new file, e.g. lines.gpkg; the extension picks the format, empty: the target feature class as GeoPackage")]
    public string TargetFileName { get; set; } = "";

    [PipeParameter(Label = "Target format", Order = 3, Expressions = false, Advanced = true, ShowWhen = nameof(Target), ShowWhenValues = ["file"],
        Description = "Format of the new file when its name doesn't tell, e.g. Shape files (ZIP); Auto goes by the extension, else GeoPackage")]
    public GisFileFormat TargetFormat { get; set; } = GisFileFormat.Auto;

    [PipeOptions(Refreshable = true, AllowCustomValue = true)]
    [PipeParameter(Label = "Target feature class", Order = 4, Expressions = false, Placeholder = "lv_lines_copy",
        Description = "Name of the target feature class; empty takes the name of the source")]
    public string TargetFeatureClass { get; set; } = "";

    [PipeParameter(Label = "Mode", Order = 5, Expressions = false,
        Description = "Create, add to or replace the target feature class; a new file is always created, so Append needs a credential")]
    public GisCopyMode Mode { get; set; } = GisCopyMode.Create;

    [PipeParameter(Label = "Where", Order = 6, Code = true, CodeLanguage = "sql",
        Description = "Fixed filter in the SQL dialect of the source, e.g. status = 'active'; not evaluated, so it holds no {{ }}")]
    public string Where { get; set; } = "";

    [PipeParameter(Label = "Spatial filter", Order = 7, Expressions = false, Description = "How the features relate to the filter geometry")]
    public GisSpatialFilter SpatialFilter { get; set; } = GisSpatialFilter.None;

    [PipeParameter(Label = "Filter geometry", Order = 8, ShowWhen = nameof(SpatialFilter), ShowWhenValues = ["intersects", "envelopeIntersects", "within", "contains"],
        Description = "A GeoJSON geometry or feature, or a bounding box [minx, miny, maxx, maxy]")]
    public JsonNode? FilterGeometry { get; set; }

    [PipeParameter(Label = "Filter geometry SRS", Order = 9, ShowWhen = nameof(SpatialFilter), ShowWhenValues = ["intersects", "envelopeIntersects", "within", "contains"],
        Description = "EPSG code of the filter geometry; empty means that of the source feature class")]
    public JsonNode? FilterSrs { get; set; }

    [PipeParameter(Label = "Additional fields", Order = 10, ShowWhen = nameof(Mode), ShowWhenValues = ["create", "replace"],
        Description = "Fields to add to the target, e.g. [{ \"name\": \"status\", \"type\": \"text\", \"size\": 20 }]; they stay empty")]
    public JsonNode? AdditionalFields { get; set; }

    [PipeParameter(Label = "Exclude fields", Order = 11, Expressions = false, ShowWhen = nameof(Mode), ShowWhenValues = ["create", "replace"],
        Description = "Comma-separated fields of the source to leave out, e.g. internal_note")]
    public string ExcludeFields { get; set; } = "";

    [PipeParameter(Label = "Target SRS", Order = 12, Expressions = false,
        Description = "EPSG code of the target; 0 takes that of the source (Create, Replace) or of the existing target feature class (Append)")]
    [Range(0, int.MaxValue)]
    public int TargetSrs { get; set; }

    [PipeParameter(Label = "Batch size", Order = 13, Expressions = false, Advanced = true,
        Description = "Features per write call, each in its own transaction; 0 uses the suggestion of the data source")]
    [Range(0, 100000)]
    public int BatchSize { get; set; }

    [PipeParameter(Label = "Index bounds", Order = 14, Advanced = true, ShowWhen = nameof(Mode), ShowWhenValues = ["create", "replace"],
        Description = "Bounds of the spatial index of a gView FDB target in its srs, e.g. [-115000, 140000, 75000, 400000]; empty takes those of a gView FDB source, or the extent of the data")]
    public JsonNode? IndexBounds { get; set; }

    [PipeParameter(Label = "Index levels", Order = 15, Expressions = false, Advanced = true, ShowWhen = nameof(Mode), ShowWhenValues = ["create", "replace"],
        Description = "Depth of the BinaryTree2 of a gView FDB target, e.g. 16; 0 follows the number of features")]
    [Range(0, 62)]
    public int IndexLevels { get; set; }

    [PipeParameter(Label = "Spatial index", Order = 16, Expressions = false, Advanced = true,
        Description = "When the spatial index of a gView FDB target is rebuilt after copying")]
    public GisSpatialIndexMode SpatialIndex { get; set; } = GisSpatialIndexMode.Auto;
}

[PipeNode("5a9c3e7b-4d1f-4b82-8e6a-7c0d2f4b9a31", "Copy Feature Class",
    Category = "GIS",
    Description = "Copies a feature class, with its schema and features, to the same or another gView data source, from a file attached to the item or into a new file, "
                  + "e.g. a zipped shape file into a GeoPackage. "
                  + "The features go from one data source to the other without passing through the workflow, so it suits volumes too large for items. "
                  + "Needs Allow schema changes in the credential of the target to create or replace it.")]
[PipeNodeExamples]
public sealed class CopyFeatureClassNode : IPipeNode<CopyFeatureClassParameters>, IPipeParameterOptions, IPipeNodeTitle
{
    // e.g. "lv_lines → lv_lines_copy (Replace)"
    public string? GetTitle(JsonObject parameters)
    {
        if (GisNodeTitles.Text(parameters["sourceFeatureClass"]) is not { } source)
        {
            return null;
        }
        var target = GisNodeTitles.Text(parameters["targetFeatureClass"]) ?? source;
        return $"{source} → {target} ({GisNodeTitles.Label(parameters, "mode", GisCopyMode.Create)})";
    }

    private readonly IServiceProvider? _services;

    public CopyFeatureClassNode() { }

    /// <summary>The services let the editor list the feature classes of the selected data source.</summary>
    public CopyFeatureClassNode(IServiceProvider services) { _services = services; }

    public Task<IReadOnlyList<PipeParameterOption>> GetOptionsAsync(string parameter, JsonObject parameters, bool refresh, CancellationToken cancellationToken)
        => parameter.Equals("targetFeatureClass", StringComparison.OrdinalIgnoreCase)
            ? GisFeatureClassOptions.GetAsync(_services, parameter, parameters, "targetFeatureClass", "targetCredentialId", cancellationToken)
            : GisFeatureClassOptions.GetAsync(_services, parameter, parameters, "sourceFeatureClass", "sourceCredentialId", cancellationToken);

    public async Task<PipeNodeResult> ExecuteAsync(IPipeNodeContext context, CancellationToken cancellationToken)
    {
        var items = context.GetInput();
        // the where clause is never evaluated
        var where = context.RawParameters["where"]?.GetValue<string>() ?? "";
        var parameters = context.GetParameters<CopyFeatureClassParameters>(items.Count > 0 ? items[0] : null);
        if (parameters.Source == GisSource.Credential)
        {
            return PipeNodeResult.FromMain([await CopyOneAsync(context, null, parameters, where, cancellationToken)]);
        }

        // a file source: one copy per input item, each with the file attached to it (ADR 0010)
        var output = new List<PipeItem>();
        for (var i = 0; i < items.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            output.Add(await CopyOneAsync(context, items[i], i == 0 ? parameters : context.GetParameters<CopyFeatureClassParameters>(items[i], i), where, cancellationToken));
        }
        return PipeNodeResult.FromMain(output);
    }

    /// <summary>One copy: from a credential or the file of <paramref name="item"/>, to a credential or a new file attached to the result.</summary>
    static private async Task<PipeItem> CopyOneAsync(IPipeNodeContext context, PipeItem? item, CopyFeatureClassParameters parameters, string where,
        CancellationToken cancellationToken)
    {
        if ((parameters.Source == GisSource.Credential && string.IsNullOrEmpty(parameters.SourceCredentialId))
            || (parameters.Target == GisTarget.Credential && string.IsNullOrEmpty(parameters.TargetCredentialId)))
        {
            throw new PipeException("Select the source and the target data source");
        }
        if (parameters.Source == GisSource.Credential && string.IsNullOrWhiteSpace(parameters.SourceFeatureClass))
        {
            throw new PipeException("Enter the source feature class");
        }
        if (parameters.Target == GisTarget.File && parameters.Mode == GisCopyMode.Append)
        {
            throw new PipeException("A new file starts empty, so there is nothing to append to; choose Create, or a target credential");
        }

        var stopwatch = Stopwatch.StartNew();
        using var temp = parameters.Source == GisSource.File || parameters.Target == GisTarget.File ? new GisTempFolder(context.ExecutionId) : null;

        var sourceCredential = parameters.Source == GisSource.File
            ? await GisFiles.OpenAsync(context, item!, parameters.SourceAttachment, parameters.SourceFormat, temp!, cancellationToken,
                parameters.SourceFileSrs > 0 ? parameters.SourceFileSrs : null)
            : await context.GetCredentialAsync<GisDatasourceCredential>(parameters.SourceCredentialId!, cancellationToken);
        var targetFormat = parameters.Target == GisTarget.File ? GisFiles.TargetFormat(parameters.TargetFormat, parameters.TargetFileName) : GisFileFormat.Auto;

        GisFiles.NewFile? file = null;
        string sourceName, targetName;
        int count;
        using (var sourceDataset = await GisDatasets.OpenAsync(sourceCredential))
        {
            var source = parameters.Source == GisSource.File
                ? await GisFiles.FeatureClassAsync(sourceDataset, parameters.SourceFeatureClass)
                : await GisDatasets.FeatureClassAsync(sourceDataset, parameters.SourceFeatureClass);
            targetName = string.IsNullOrWhiteSpace(parameters.TargetFeatureClass) ? source.Name : parameters.TargetFeatureClass.Trim();
            if (parameters.Source == GisSource.Credential && parameters.Target == GisTarget.Credential
                && parameters.SourceCredentialId == parameters.TargetCredentialId && targetName.Equals(source.Name, StringComparison.OrdinalIgnoreCase))
            {
                throw new PipeException($"Source and target are the same feature class '{source.Name}'; give the target another name or data source");
            }

            GisDatasourceCredential targetCredential;
            if (parameters.Target == GisTarget.File)
            {
                file = await GisFiles.CreateAsync(temp!, targetFormat, GisFiles.TargetFileName(parameters.TargetFileName, targetName, targetFormat), targetName);
                targetCredential = file.Credential;
            }
            else
            {
                targetCredential = await context.GetCredentialAsync<GisDatasourceCredential>(parameters.TargetCredentialId!, cancellationToken);
            }

            using var targetDataset = await GisDatasets.OpenAsync(targetCredential);
            // the schema first: a failure here changes nothing but the target
            var target = parameters.Mode == GisCopyMode.Append
                ? await GisDatasets.FeatureClassAsync(targetDataset, targetName)
                : await CreateTargetAsync(targetDataset, targetCredential, source, sourceDataset, targetName, parameters, context.Logger);

            (count, var written) = await CopyAsync(source, target, parameters, where, cancellationToken);
            await GisSpatialIndex.AfterWriteAsync(context, targetDataset, target, parameters.SpatialIndex, written, cancellationToken);
            sourceName = source.Name;
            targetName = target.Name;
        }

        var result = new PipeItem(new JsonObject
        {
            ["source"] = sourceName,
            ["target"] = targetName,
            ["copied"] = count
        });
        if (file is not null)
        {
            // the datasets are closed: the file is complete
            result.Json["fileName"] = file.FileName;
            result.Binary[GisFiles.DefaultAttachment] = await file.AttachAsync(context, cancellationToken);
        }
        stopwatch.Stop();
        result.Json["seconds"] = Math.Round(stopwatch.Elapsed.TotalSeconds, 2);
        context.Logger.LogInformation("{Count} feature(s) copied from {Source} to {Target} in {Seconds:0.0} s",
            count, sourceName, file?.FileName ?? targetName, stopwatch.Elapsed.TotalSeconds);
        return result;
    }

    static private async Task<IFeatureClass> CreateTargetAsync(IFeatureDataset dataset, GisDatasourceCredential credential, IFeatureClass source,
        IFeatureDataset sourceDataset, string name, CopyFeatureClassParameters parameters, ILogger logger)
    {
        // the same code as the node Feature Class: the schema of the source with the extra and left out fields
        await FeatureClassNode.CreateAsync(dataset, credential, new FeatureClassParameters
        {
            Operation = GisFeatureClassOperation.Create,
            FeatureClass = name,
            IfExists = parameters.Mode == GisCopyMode.Replace ? GisIfExists.Replace : GisIfExists.Fail,
            TargetSrs = parameters.TargetSrs,
            AdditionalFields = parameters.AdditionalFields,
            ExcludeFields = parameters.ExcludeFields,
            IndexBounds = parameters.IndexBounds,
            IndexLevels = parameters.IndexLevels
        }, GisSchema.ToItem(source), logger, await InheritedIndexAsync(source, sourceDataset, parameters));

        return await GisDatasets.FeatureClassAsync(dataset, name);
    }

    /// <summary>
    /// The index definition of the source when the target has its srs: that of a gView FDB source, else the extent of the
    /// source. In another srs the target builds its index from the copied data.
    /// </summary>
    static private async Task<GisSpatialIndex.Inherited?> InheritedIndexAsync(IFeatureClass source, IFeatureDataset sourceDataset, CopyFeatureClassParameters parameters)
    {
        var sourceSrs = GisSpatialReferences.Epsg(source);
        if (parameters.TargetSrs > 0 && parameters.TargetSrs != sourceSrs)
        {
            return null;
        }

        if (sourceDataset.Database is IFDBSpatialIndexMaintenance maintenance
            && await maintenance.SpatialIndexInfo(source.Name) is { Exists: true, HasFixedBounds: true } info)
        {
            return new GisSpatialIndex.Inherited(info.Bounds, info.Levels, info.StorageType, 0);
        }
        try
        {
            if (source.Envelope is { } envelope && !Envelope.IsNull(envelope))
            {
                return new GisSpatialIndex.Inherited(envelope, 0, null, Math.Max(await source.CountFeatures(), 0));
            }
        }
        catch (NotImplementedException)
        {
            // e.g. GeoJSON knows neither: the target builds its index from the copied data
        }
        return null;
    }

    /// <returns>The number of copied features and their envelope in the srs of the target.</returns>
    static private async Task<(int Count, IEnvelope? Envelope)> CopyAsync(IFeatureClass source, IFeatureClass target, CopyFeatureClassParameters parameters, string where,
        CancellationToken cancellationToken)
    {
        IEnvelope? envelope = null;
        var updater = GisDatasets.Updater(target);
        var batchSize = parameters.BatchSize > 0
            ? parameters.BatchSize
            : Math.Max(updater.SuggestedInsertFeatureCountPerTransaction, 100);

        var filter = ReadFeaturesNode.CreateFilter(source, new ReadFeaturesParameters
        {
            SpatialFilter = parameters.SpatialFilter,
            FilterGeometry = parameters.FilterGeometry,
            FilterSrs = parameters.FilterSrs
        }, where);

        // the source projects the geometries into the coordinate system of the target
        var sourceSrs = GisSpatialReferences.Epsg(source);
        var targetSrs = GisSpatialReferences.Epsg(target);
        if (targetSrs is > 0 && sourceSrs != targetSrs)
        {
            if (sourceSrs is null)
            {
                throw new PipeException($"The coordinate system of '{source.Name}' is unknown; it can't be projected");
            }
            filter.SetFeatureSpatialReference(GisSpatialReferences.FromEpsg(targetSrs.Value), null);
        }

        var targetFields = target.Fields.ToEnumerable()
            .Where(f => !f.name.Equals(target.IDFieldName, StringComparison.OrdinalIgnoreCase)
                        && !f.name.Equals(target.ShapeFieldName, StringComparison.OrdinalIgnoreCase))
            .Select(f => f.name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var excluded = parameters.ExcludeFields.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var total = 0;
        var batch = new List<IFeature>(batchSize);
        using var cursor = await source.GetFeatures(filter);
        IFeature? feature;
        while (cursor is not null && (feature = await cursor.NextFeature()) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var copy = new Feature { Shape = feature.Shape };
            envelope = GisSpatialIndex.Union(envelope, feature.Shape);
            foreach (var field in feature.Fields)
            {
                if (targetFields.Contains(field.Name) && !excluded.Contains(field.Name))
                {
                    copy.Fields.Add(new FieldValue(target.FindField(field.Name)!.name, field.Value));
                }
            }
            batch.Add(copy);

            if (batch.Count >= batchSize)
            {
                total += await WriteAsync(updater, target, batch, total);
            }
        }

        if (batch.Count > 0)
        {
            total += await WriteAsync(updater, target, batch, total);
        }
        WriteFeaturesNode.Flush(updater, target);
        return (total, envelope);
    }

    static private async Task<int> WriteAsync(IFeatureUpdater updater, IFeatureClass target, List<IFeature> batch, int copied)
    {
        var count = batch.Count;
        if (!await updater.Insert(target, batch))
        {
            throw new PipeException($"Can't insert features into '{target.Name}' after {copied} copied feature(s): {updater.LastErrorMessage}");
        }
        batch.Clear();
        return count;
    }
}

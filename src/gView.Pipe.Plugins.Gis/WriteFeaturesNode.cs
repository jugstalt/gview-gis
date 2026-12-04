using gView.Framework.Core.Data;
using gView.Framework.Core.Data.Cursors;
using gView.Framework.Core.FDB;
using gView.Framework.Core.Geometry;
using gView.Framework.Data.Filters;
using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Plugins.Gis.FeatureSets;
using Microsoft.Extensions.Logging;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

public enum GisWriteMode
{
    [PipeEnumValue("Adds every item as a new feature")]
    Insert,

    [PipeEnumValue("Changes the features with the item's key; only the properties the item has, the geometry only when it has one")]
    Update,

    [PipeEnumValue("Changes the features with the item's key, and adds items whose key isn't there yet")]
    Upsert,

    [PipeEnumValue("Removes the features with the item's key")]
    Delete,

    [PipeEnumValue("Sets fixed values on all features of a where clause, without items, e.g. a default colour before the computed ones are written", Label = "Update where")]
    UpdateWhere
}

public enum GisWriteOnError
{
    [PipeEnumValue("The first item that can't be written stops the node; batches written before stay written")]
    Stop,

    [PipeEnumValue("Items that can't be written go to the Error output with the reason; the others are written", Label = "Skip item")]
    SkipItem
}

public enum GisWriteGeometry
{
    [PipeEnumValue("Writes the geometry of items that have one; an update leaves the geometry of the others", Label = "If present")]
    IfPresent,

    [PipeEnumValue("Never writes the geometry, e.g. to change only attributes")]
    Never,

    [PipeEnumValue("Every item needs a geometry; an item without one can't be written")]
    Always
}

public enum GisUnknownProperties
{
    [PipeEnumValue("Leaves out properties the feature class has no field for")]
    Ignore,

    [PipeEnumValue("An item with a property the feature class has no field for can't be written")]
    Fail
}

public sealed class WriteFeaturesParameters
{
    [PipeParameter(Label = "Target", Order = 0, Expressions = false,
        Description = "Where the features go: a credential, or a new file attached to the output item, e.g. a GeoPackage to mail")]
    public GisTarget Target { get; set; } = GisTarget.Credential;

    [PipeCredential(GisDatasourceCredential.TypeId)]
    [PipeParameter(Label = "Data source", Order = 1, Expressions = false, ShowWhen = nameof(Target), ShowWhenValues = ["credential"],
        Description = "gView Datasource credential, e.g. the PostGIS database of the grid")]
    public string? CredentialId { get; set; }

    [PipeParameter(Label = "File name", Order = 1, ShowWhen = nameof(Target), ShowWhenValues = ["file"],
        Description = "Name of the new file, e.g. lines.gpkg or lines_{{ $now.toFormat('yyyyMMdd') }}.zip; the extension picks the format, empty: the feature class as GeoPackage")]
    public string FileName { get; set; } = "";

    [PipeParameter(Label = "Format", Order = 1, Expressions = false, Advanced = true, ShowWhen = nameof(Target), ShowWhenValues = ["file"],
        Description = "Format of the new file when the file name doesn't tell, e.g. Shape files (ZIP); Auto goes by the extension, else GeoPackage")]
    public GisFileFormat FileFormat { get; set; } = GisFileFormat.Auto;

    [PipeOptions(Refreshable = true, AllowCustomValue = true), PipeParameter(Label = "Feature class", Order = 2, Expressions = false,
        Description = "Feature class (table) to write, one of the data source; in a new file the name of its feature class, empty: the file name")]
    public string FeatureClass { get; set; } = "";

    [PipeParameter(Label = "Schema", Order = 2, Advanced = true, ShowWhen = nameof(Target), ShowWhenValues = ["file"],
        Description = "Schema of the new feature class as Describe of Feature Class gives it, e.g. {{ $('Describe').item.json }}; empty: guessed from the first 1,000 features")]
    public JsonNode? Schema { get; set; }

    [PipeParameter(Label = "Mode", Order = 3, Expressions = false, ShowWhen = nameof(Target), ShowWhenValues = ["credential"],
        Description = "Add, change or remove features; a new file is always written with Insert")]
    public GisWriteMode Mode { get; set; } = GisWriteMode.Insert;

    [PipeParameter(Label = "Where", Order = 4, Code = true, CodeLanguage = "sql", ShowWhen = nameof(Mode), ShowWhenValues = ["updateWhere"],
        Description = "Which features get the values, in the SQL dialect of the source, e.g. STAT_COLOR IS NULL; empty: all features. Fixed text, not evaluated")]
    public string Where { get; set; } = "";

    [PipeParameter(Label = "Values", Order = 5, ShowWhen = nameof(Mode), ShowWhenValues = ["updateWhere"],
        Description = "Field → value set on every feature of the where clause, e.g. STAT_COLOR → 999")]
    public Dictionary<string, JsonNode?> Values { get; set; } = new();

    [PipeParameter(Label = "Key field", Order = 4, Expressions = false, ShowWhen = nameof(Mode), ShowWhenValues = ["update", "upsert", "delete"],
        Description = "Field that identifies a feature, e.g. line_id, with its value in the item's properties; empty, id or the id field of the feature class (e.g. FDB_OID) uses the object id in the item's id")]
    public string KeyField { get; set; } = "";

    [PipeParameter(Label = "Write fields", Order = 5, Expressions = false, ShowWhen = nameof(Mode), ShowWhenValues = ["insert", "update", "upsert"],
        Description = "Comma-separated fields to write, e.g. status, checked_at; empty writes all properties. Other properties of the item stay as they are")]
    public string WriteFields { get; set; } = "";

    [PipeParameter(Label = "Write geometry", Order = 6, Expressions = false, ShowWhen = nameof(Mode), ShowWhenValues = ["insert", "update", "upsert"],
        Description = "Whether the geometry is written; Never changes only attributes")]
    public GisWriteGeometry WriteGeometry { get; set; } = GisWriteGeometry.IfPresent;

    [PipeParameter(Label = "On error", Order = 7, Expressions = false, Description = "What an item that can't be written does")]
    public GisWriteOnError OnError { get; set; } = GisWriteOnError.Stop;

    [PipeParameter(Label = "Field mapping", Order = 8, Expressions = false, Advanced = true, ShowWhen = nameof(Mode), ShowWhenValues = ["insert", "update", "upsert", "delete"],
        Description = "Renames properties on the way: field of the feature class → property of the item, e.g. line_id → name. Other properties keep their names")]
    public Dictionary<string, string> FieldMapping { get; set; } = new();

    [PipeParameter(Label = "Unknown properties", Order = 9, Expressions = false, Advanced = true, ShowWhen = nameof(Mode), ShowWhenValues = ["insert", "update", "upsert"],
        Description = "What to do with properties the feature class has no field for")]
    public GisUnknownProperties UnknownProperties { get; set; } = GisUnknownProperties.Ignore;

    [PipeParameter(Label = "Item SRS", Order = 10, Expressions = false, Advanced = true,
        Description = "EPSG code of the items' geometries when they have no srs, e.g. 4326; 0 means that of the feature class")]
    public int ItemSrs { get; set; }

    [PipeParameter(Label = "Batch size", Order = 11, Expressions = false, Advanced = true,
        Description = "Features per write call, each in its own transaction; 0 uses the suggestion of the data source")]
    [Range(0, 100000)]
    public int BatchSize { get; set; }

    [PipeParameter(Label = "Spatial index", Order = 12, Expressions = false, Advanced = true, ShowWhen = nameof(Mode), ShowWhenValues = ["insert", "update", "upsert"],
        Description = "When the spatial index of a gView FDB feature class is rebuilt after writing")]
    public GisSpatialIndexMode SpatialIndex { get; set; } = GisSpatialIndexMode.Auto;
}

[PipeNode("8d2f4b6a-1c3e-4f5a-9b7d-0e2c4a6b8d13", "Write Features",
    Category = "GIS",
    Description = "Writes GeoJSON items as features into a gView data source (PostGIS, SDE, shape files, …): "
                  + "insert, update, upsert or delete by a key field, or fixed values for all features of a where clause. Geometries are projected into the coordinate system of the feature class. "
                  + "Or into a new file (GeoPackage, zipped shape files, gView FDB, GML, KML/KMZ, DXF) attached to the output item.")]
[PipeNodeExamples]
public sealed class WriteFeaturesNode : IPipeNode<WriteFeaturesParameters>, IPipeParameterOptions, IPipeDynamicPorts, IPipeNodeTitle
{
    // e.g. "lv_lines (Update)"
    public string? GetTitle(JsonObject parameters)
        => GisNodeTitles.Of(parameters, "featureClass", GisNodeTitles.Label(parameters, "mode", GisWriteMode.Insert));

    private readonly IServiceProvider? _services;

    public WriteFeaturesNode() { }

    /// <summary>The services let the editor list the feature classes of the selected data source.</summary>
    public WriteFeaturesNode(IServiceProvider services) { _services = services; }

    public Task<IReadOnlyList<PipeParameterOption>> GetOptionsAsync(string parameter, JsonObject parameters, bool refresh, CancellationToken cancellationToken)
        => GisFeatureClassOptions.GetAsync(_services, parameter, parameters, "featureClass", "credentialId", cancellationToken);

    public IReadOnlyList<PipePort> GetInputs(JsonObject parameters) => [new PipePort(PipePorts.Main)];

    // items that can't be written have an output of their own, in the way of the error output of the engine
    public IReadOnlyList<PipePort> GetOutputs(JsonObject parameters)
        => parameters["onError"]?.ToString().Equals("skipItem", StringComparison.OrdinalIgnoreCase) == true
            ? [new PipePort(PipePorts.Main), new PipePort(PipePorts.Error, "Error")]
            : [new PipePort(PipePorts.Main)];

    public async Task<PipeNodeResult> ExecuteAsync(IPipeNodeContext context, CancellationToken cancellationToken)
    {
        var input = GisFeatureSets.Input(context);
        var items = input.Items;
        var updateWhere = context.RawParameters["mode"]?.ToString().Equals("updateWhere", StringComparison.OrdinalIgnoreCase) == true;
        if (items.Count == 0 && !updateWhere)
        {
            return PipeNodeResult.FromMain([]);
        }

        // one feature class for all items: these parameters take no expressions
        var parameters = context.GetParameters<WriteFeaturesParameters>(items.Count > 0 && !input.IsSets ? items[0] : null);
        if (parameters.Target == GisTarget.File)
        {
            return await WriteFileAsync(context, input, parameters, cancellationToken);
        }
        if (string.IsNullOrEmpty(parameters.CredentialId))
        {
            throw new PipeException("Select a data source");
        }
        if (string.IsNullOrWhiteSpace(parameters.FeatureClass))
        {
            throw new PipeException("Enter the feature class to write");
        }
        var credential = await context.GetCredentialAsync<GisDatasourceCredential>(parameters.CredentialId, cancellationToken);

        using var dataset = await GisDatasets.OpenAsync(credential);
        return (await WriteToAsync(context, input, parameters, dataset, parameters.FeatureClass, cancellationToken)).Result;
    }

    /// <summary>
    /// Target File (ADR 0010): a new file in the temp folder with a feature class made for the items, written with Insert
    /// and attached as <c>data</c> to one item <c>{ featureClass, written, failed, fileName }</c>; Error as with a credential.
    /// </summary>
    static private async Task<PipeNodeResult> WriteFileAsync(IPipeNodeContext context, GisInput input, WriteFeaturesParameters parameters, CancellationToken cancellationToken)
    {
        if (parameters.Mode != GisWriteMode.Insert)
        {
            throw new PipeException("A new file starts empty, so it is written with Insert; Update, Upsert, Delete and Update where need a credential");
        }
        var format = GisFiles.TargetFormat(parameters.FileFormat, parameters.FileName);
        var className = !string.IsNullOrWhiteSpace(parameters.FeatureClass) ? parameters.FeatureClass.Trim()
            : !string.IsNullOrWhiteSpace(parameters.FileName) ? Path.GetFileNameWithoutExtension(GisFiles.SafeFileName(parameters.FileName, "features"))
            : "features";
        var fileName = GisFiles.TargetFileName(parameters.FileName, className, format);
        var schema = FeatureClassNode.SchemaOf(parameters.Schema)
                     ?? await GisSchemaGuess.FromInputAsync(input, className, parameters.ItemSrs, cancellationToken);

        using var temp = new GisTempFolder(context.ExecutionId);
        var file = await GisFiles.CreateAsync(temp, format, fileName, className);
        Outcome outcome;
        string created;
        using (var dataset = await GisDatasets.OpenAsync(file.Credential))
        {
            var createdSchema = await FeatureClassNode.CreateAsync(dataset, file.Credential, new FeatureClassParameters { FeatureClass = className }, schema, context.Logger);
            created = createdSchema["name"]?.ToString() ?? className;
            outcome = await WriteToAsync(context, input, parameters, dataset, created, cancellationToken);
        }

        var summary = new PipeItem(new JsonObject
        {
            ["featureClass"] = created,
            ["written"] = outcome.Written,
            ["failed"] = outcome.Failed,
            ["fileName"] = fileName
        });
        summary.Binary[GisFiles.DefaultAttachment] =await file.AttachAsync(context, cancellationToken);
        context.Logger.LogInformation("{Count:N0} feature(s) written into the new file {FileName}", outcome.Written, fileName);

        return outcome.Result.Outputs.TryGetValue(PipePorts.Error, out var errors)
            ? PipeNodeResult.FromPorts((PipePorts.Main, [summary]), (PipePorts.Error, errors))
            : PipeNodeResult.FromMain([summary]);
    }

    /// <summary>What a write gives: the result of the node and the numbers.</summary>
    private sealed record Outcome(PipeNodeResult Result, long Written, long Failed);

    static private async Task<Outcome> WriteToAsync(IPipeNodeContext context, GisInput input, WriteFeaturesParameters parameters, IFeatureDataset dataset,
        string featureClassName, CancellationToken cancellationToken)
    {
        var items = input.Items;
        var featureClass = await GisDatasets.FeatureClassAsync(dataset, featureClassName);
        var updater = GisDatasets.Updater(featureClass);
        var batchSize = parameters.BatchSize > 0
            ? parameters.BatchSize
            : Math.Max(updater.SuggestedInsertFeatureCountPerTransaction, 100);
        var writer = new Writer(featureClass, updater, parameters, batchSize);

        if (parameters.Mode == GisWriteMode.UpdateWhere)
        {
            // the where clause is never evaluated, like that of Read Features
            var where = context.RawParameters["where"]?.GetValue<string>() ?? "";
            var updated = await writer.UpdateWhereAsync(where, context.Logger, cancellationToken);
            context.Logger.LogInformation("Update where: {Count} feature(s) of {FeatureClass} updated", updated, featureClass.Name);
            return new Outcome(PipeNodeResult.FromMain([new PipeItem(new JsonObject
            {
                ["featureClass"] = featureClass.Name,
                ["where"] = where,
                ["updated"] = updated
            })]), updated, 0);
        }

        if (input.IsSets)
        {
            var (setsResult, setsWritten, setsFailed) = await WriteSetsAsync(context, input, writer, featureClass, parameters, batchSize, cancellationToken);
            Flush(updater, featureClass);
            await AfterWriteAsync(context, dataset, featureClass, parameters, writer, cancellationToken);
            return new Outcome(setsResult, setsWritten, setsFailed);
        }

        var result = await writer.WriteAsync(items.Select(item => new WriteEntry(item, null)).ToList(), cancellationToken);
        Flush(updater, featureClass);
        LogIgnored(context, writer, featureClass);
        context.Logger.LogInformation("{Mode}: {Count} feature(s) of {Items} item(s) written to {FeatureClass}, {Errors} item(s) failed",
            parameters.Mode, result.Written.Count, items.Count, featureClass.Name, result.Errors.Count);
        await AfterWriteAsync(context, dataset, featureClass, parameters, writer, cancellationToken);

        var written = result.Written.Select(w => Written(w.Entry.Item, w.Oid)).ToList();
        return new Outcome(parameters.OnError == GisWriteOnError.SkipItem
            ? PipeNodeResult.FromPorts((PipePorts.Main, written), (PipePorts.Error, result.Errors.Select(e => Failed(e.Entry.Item, e.Message))))
            : PipeNodeResult.FromMain(written), result.Written.Count, result.Errors.Count);
    }

    /// <summary>File databases (GML, KML, DXF) keep what was inserted until they are flushed; the others do nothing.</summary>
    static internal void Flush(IFeatureUpdater updater, IFeatureClass featureClass)
    {
        if (updater is IFileFeatureDatabase file && !file.Flush(featureClass))
        {
            throw new PipeException($"Can't save the features of '{featureClass.Name}': {file.LastErrorMessage}");
        }
    }

    /// <summary>
    /// Record sets are written in chunks of the batch size, so they never are in memory as a whole (gview-pipe ADR 0049).
    /// Main gets one item with the numbers, Error (Skip item) a record set of the features that failed, each with
    /// the reason in its property <c>error</c>.
    /// </summary>
    static private async Task<(PipeNodeResult Result, long Written, long Failed)> WriteSetsAsync(IPipeNodeContext context, GisInput input, Writer writer, IFeatureClass featureClass,
        WriteFeaturesParameters parameters, int batchSize, CancellationToken cancellationToken)
    {
        input = await GisFeatureSets.DetachAsync(context, input, parameters.CredentialId, cancellationToken);
        var progress = new GisProgress(context, $"written to {featureClass.Name}").CountInBackground(input.Items, cancellationToken);
        await using var errors = parameters.OnError == GisWriteOnError.SkipItem ? await GisFeatureSets.CreateAsync(context, cancellationToken: cancellationToken) : null;
        long written = 0, failed = 0;
        var chunk = new List<WriteEntry>(batchSize);

        async Task FlushAsync()
        {
            var result = await writer.WriteAsync(chunk, cancellationToken);
            written += result.Written.Count;
            failed += result.Errors.Count;
            foreach (var (entry, message) in result.Errors)
            {
                var feature = entry.Feature!;
                var properties = (JsonObject)feature.Properties.DeepClone();
                properties["error"] = message;
                errors?.Add(new GisFeature { Id = feature.Id, Properties = properties, Srs = feature.Srs, Wkb = feature.Wkb });
            }
            chunk.Clear();
        }

        await foreach (var feature in input.RawFeaturesAsync(cancellationToken: cancellationToken))
        {
            progress.Step();
            chunk.Add(new WriteEntry(feature.ToItem(withGeometry: false), feature));
            if (chunk.Count >= batchSize)
            {
                await FlushAsync();
            }
        }
        await FlushAsync();
        progress.Done();
        LogIgnored(context, writer, featureClass);

        var summary = new PipeItem(new JsonObject
        {
            ["featureClass"] = featureClass.Name,
            ["mode"] = System.Text.Json.JsonSerializer.SerializeToNode(parameters.Mode, gView.Pipe.Abstraction.Serialization.PipeJson.Options),
            ["written"] = written,
            ["failed"] = failed
        });
        context.Logger.LogInformation("{Mode}: {Written:N0} feature(s) written to {FeatureClass}, {Failed:N0} failed", parameters.Mode, written, featureClass.Name, failed);

        return (errors is not null
            ? PipeNodeResult.FromPorts((PipePorts.Main, [summary]), (PipePorts.Error, [await errors.CompleteAsync(cancellationToken)]))
            : PipeNodeResult.FromMain([summary]), written, failed);
    }

    // the spatial index of a gView FDB after features were added or changed; deleting leaves it as it is
    static private Task AfterWriteAsync(IPipeNodeContext context, IFeatureDataset dataset, IFeatureClass featureClass, WriteFeaturesParameters parameters,
        Writer writer, CancellationToken cancellationToken)
        => parameters.Mode is GisWriteMode.Insert or GisWriteMode.Update or GisWriteMode.Upsert
            ? GisSpatialIndex.AfterWriteAsync(context, dataset, featureClass, parameters.SpatialIndex, writer.Envelope, cancellationToken)
            : Task.CompletedTask;

    static private void LogIgnored(IPipeNodeContext context, Writer writer, IFeatureClass featureClass)
    {
        if (writer.IgnoredProperties.Count > 0)
        {
            context.Logger.LogWarning("Properties without a field in '{FeatureClass}' were not written: {Properties}",
                featureClass.Name, string.Join(", ", writer.IgnoredProperties.Order(StringComparer.OrdinalIgnoreCase)));
        }
    }

    static private PipeItem Written(PipeItem item, int oid)
    {
        var written = item.Clone();
        written.Json["id"] = oid;
        return written;
    }

    static private PipeItem Failed(PipeItem item, string message)
    {
        var failed = item.Clone();
        failed.Json["error"] = new JsonObject { ["message"] = message, ["type"] = nameof(PipeException) };
        return failed;
    }

    /// <summary>What is written: an item, or a feature of a set with that as item for its key and properties.</summary>
    private sealed record WriteEntry(PipeItem Item, GisFeature? Feature);

    private sealed record WriteResult(List<(WriteEntry Entry, int Oid)> Written, List<(WriteEntry Entry, string Message)> Errors);

    private sealed class Writer
    {
        private readonly IFeatureClass _featureClass;
        private readonly IFeatureUpdater _updater;
        private readonly WriteFeaturesParameters _parameters;
        private readonly int _batchSize;
        private readonly int? _classSrs;
        private readonly HashSet<string>? _writeFields;
        private readonly bool _skip;

        public Writer(IFeatureClass featureClass, IFeatureUpdater updater, WriteFeaturesParameters parameters, int batchSize)
        {
            _featureClass = featureClass;
            _updater = updater;
            _parameters = parameters;
            _batchSize = batchSize;
            _classSrs = GisSpatialReferences.Epsg(featureClass);
            _skip = parameters.OnError == GisWriteOnError.SkipItem;

            var fields = parameters.WriteFields.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (fields.Length > 0)
            {
                _writeFields = new HashSet<string>(fields.Select(f => featureClass.FindField(f)?.name
                    ?? throw new PipeException($"The feature class '{featureClass.Name}' has no field '{f}' to write")), StringComparer.OrdinalIgnoreCase);
            }
            foreach (var target in parameters.FieldMapping.Keys)
            {
                if (featureClass.FindField(target) is null)
                {
                    throw new PipeException($"The feature class '{featureClass.Name}' has no field '{target}' (field mapping)");
                }
            }
        }

        /// <summary>Names of item properties the feature class has no field for.</summary>
        public HashSet<string> IgnoredProperties { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The envelope of the geometries written, in the srs of the feature class; null without geometries.</summary>
        public IEnvelope? Envelope { get; private set; }

        /// <summary>Insert, update, upsert or delete, as the mode says.</summary>
        public Task<WriteResult> WriteAsync(IReadOnlyList<WriteEntry> entries, CancellationToken cancellationToken) => _parameters.Mode switch
        {
            GisWriteMode.Insert => InsertAsync(entries, cancellationToken),
            GisWriteMode.Delete => DeleteAsync(entries, cancellationToken),
            _ => UpdateAsync(entries, upsert: _parameters.Mode == GisWriteMode.Upsert, cancellationToken)
        };

        private async Task<WriteResult> InsertAsync(IReadOnlyList<WriteEntry> entries, CancellationToken cancellationToken)
        {
            var errors = new List<(WriteEntry, string)>();
            var features = new List<(WriteEntry Entry, IFeature Feature)>();
            foreach (var entry in entries)
            {
                if (Try(() => ToFeature(entry, oid: 0), entry, errors) is { } feature)
                {
                    features.Add((entry, feature));
                }
            }

            var written = await WriteAsync(features, insert: true, errors, cancellationToken);
            return new WriteResult(written.Select(w => (w.Entry, w.Feature.OID)).ToList(), errors);
        }

        private async Task<WriteResult> UpdateAsync(IReadOnlyList<WriteEntry> entries, bool upsert, CancellationToken cancellationToken)
        {
            var errors = new List<(WriteEntry, string)>();
            var updates = new List<(WriteEntry Entry, IFeature Feature)>();
            var inserts = new List<(WriteEntry Entry, IFeature Feature)>();
            foreach (var entry in entries)
            {
                try
                {
                    var oids = await FindAsync(entry.Item);
                    if (oids.Count == 0)
                    {
                        if (!upsert)
                        {
                            throw new PipeException($"No feature with the key {KeyText(entry.Item)} in '{_featureClass.Name}'");
                        }
                        inserts.Add((entry, ToFeature(entry, oid: 0)));
                    }
                    updates.AddRange(oids.Select(oid => (entry, ToFeature(entry, oid))));
                }
                catch (PipeException ex) when (_skip)
                {
                    errors.Add((entry, ex.Message));
                }
            }

            var written = await WriteAsync(updates, insert: false, errors, cancellationToken);
            written.AddRange(await WriteAsync(inserts, insert: true, errors, cancellationToken));
            return new WriteResult(written.Select(w => (w.Entry, w.Feature.OID)).ToList(), errors);
        }

        private async Task<WriteResult> DeleteAsync(IReadOnlyList<WriteEntry> entries, CancellationToken cancellationToken)
        {
            var written = new List<(WriteEntry, int)>();
            var errors = new List<(WriteEntry, string)>();
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    foreach (var oid in await FindAsync(entry.Item))
                    {
                        Check(await _updater.Delete(_featureClass, oid), "delete");
                        written.Add((entry, oid));
                    }
                }
                catch (PipeException ex) when (_skip)
                {
                    errors.Add((entry, ex.Message));
                }
            }
            return new WriteResult(written, errors);
        }

        /// <summary>
        /// Sets the fixed values on every feature of the where clause: the object ids are read first (the cursor is closed before
        /// writing, some sources lock the table while reading), then updated in batches.
        /// </summary>
        public async Task<int> UpdateWhereAsync(string where, ILogger logger, CancellationToken cancellationToken)
        {
            if (_parameters.Values.Count == 0)
            {
                throw new PipeException("Set Values: the fields and values to write, e.g. STAT_COLOR → 999");
            }
            var values = new List<(string Field, object? Value)>();
            foreach (var (name, value) in _parameters.Values)
            {
                var field = _featureClass.FindField(name.Trim())
                    ?? throw new PipeException($"The feature class '{_featureClass.Name}' has no field '{name}'");
                if (field.name.Equals(_featureClass.IDFieldName, StringComparison.OrdinalIgnoreCase)
                    || field.name.Equals(_featureClass.ShapeFieldName, StringComparison.OrdinalIgnoreCase))
                {
                    throw new PipeException($"'{field.name}' can't be set by Update where");
                }
                values.Add((field.name, GisGeoJson.ToFieldValue(value)));
            }

            var oids = new List<int>();
            var filter = new QueryFilter { SubFields = _featureClass.IDFieldName, WhereClause = where.Trim() };
            using (var cursor = await _featureClass.GetFeatures(filter))
            {
                IFeature? feature;
                while (cursor is not null && (feature = await cursor.NextFeature()) is not null)
                {
                    if ((oids.Count & 1023) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    oids.Add(feature.OID);
                }
            }
            logger.LogInformation("Update where: {Count} feature(s) of {FeatureClass} to update", oids.Count, _featureClass.Name);

            int updated = 0;
            long last = Environment.TickCount64;
            foreach (var batch in oids.Chunk(_batchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var features = batch.Select(oid =>
                {
                    var feature = new Feature { OID = oid };
                    foreach (var (field, value) in values)
                    {
                        feature.Fields.Add(new FieldValue(field, value));
                    }
                    return (IFeature)feature;
                }).ToList();
                Check(await _updater.Update(_featureClass, features), "update");
                updated += batch.Length;

                if (Environment.TickCount64 - last >= 2000)
                {
                    last = Environment.TickCount64;
                    logger.LogInformation("Update where: {Updated}/{Count} feature(s) updated", updated, oids.Count);
                }
            }
            return updated;
        }

        // writes in batches; when a batch fails and items may be skipped, its items are written one by one
        private async Task<List<(WriteEntry Entry, IFeature Feature)>> WriteAsync(List<(WriteEntry Entry, IFeature Feature)> entries, bool insert,
            List<(WriteEntry, string)> errors, CancellationToken cancellationToken)
        {
            var written = new List<(WriteEntry Entry, IFeature Feature)>();
            foreach (var batch in entries.Chunk(_batchSize))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await RunAsync(batch, insert))
                {
                    written.AddRange(batch);
                    continue;
                }

                if (!_skip)
                {
                    Check(false, insert ? "insert" : "update");
                }
                foreach (var entry in batch)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (await RunAsync([entry], insert))
                    {
                        written.Add(entry);
                    }
                    else
                    {
                        errors.Add((entry.Entry, $"Can't {(insert ? "insert" : "update")} the feature: {_updater.LastErrorMessage}"));
                    }
                }
            }
            return written;
        }

        private async Task<bool> RunAsync((WriteEntry Entry, IFeature Feature)[] batch, bool insert)
        {
            var features = batch.Select(b => b.Feature).ToList();
            return insert
                ? await _updater.Insert(_featureClass, features, returnIds: true)
                : await _updater.Update(_featureClass, features);
        }

        // the feature of an item; an item that can't be converted is an error item when items may be skipped
        private IFeature? Try(Func<IFeature> convert, WriteEntry entry, List<(WriteEntry, string)> errors)
        {
            try
            {
                return convert();
            }
            catch (PipeException ex) when (_skip)
            {
                errors.Add((entry, ex.Message));
                return null;
            }
        }

        // object ids of the features with the item's key
        private async Task<List<int>> FindAsync(PipeItem item)
        {
            if (IsObjectIdKey(item))
            {
                // read from the JSON text: an id another node set as long (or double) is the same number
                return item.Json["id"] is JsonValue id
                       && int.TryParse(id.ToJsonString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var oid)
                       && oid > 0
                    ? [oid]
                    : throw new PipeException("The item has no object id in 'id'; set a key field or read the features first");
            }

            var field = GisGeoJson.ToSqlField(_featureClass, _parameters.KeyField);
            var value = Properties(item)[field] ?? item.Json[field];
            var filter = new QueryFilter
            {
                SubFields = _featureClass.IDFieldName,
                WhereClause = $"{field} = {GisGeoJson.ToSqlLiteral(value)}"
            };

            var oids = new List<int>();
            using var cursor = await _featureClass.GetFeatures(filter);
            IFeature? feature;
            while (cursor is not null && (feature = await cursor.NextFeature()) is not null)
            {
                oids.Add(feature.OID);
            }
            return oids;
        }

        // the object id of the item is the key: no key field, or the id field of the feature class (e.g. FDB_OID) or "id" when the item has no property of that name
        private bool IsObjectIdKey(PipeItem item)
        {
            var key = _parameters.KeyField.Trim();
            return key.Length == 0
                || ((key.Equals("id", StringComparison.OrdinalIgnoreCase) || key.Equals(_featureClass.IDFieldName, StringComparison.OrdinalIgnoreCase))
                    && Properties(item)[key] is null);
        }

        private string KeyText(PipeItem item)
            => IsObjectIdKey(item)
                ? $"id = {item.Json["id"]?.ToJsonString()}"
                : $"{_parameters.KeyField} = {(Properties(item)[_parameters.KeyField] ?? item.Json[_parameters.KeyField])?.ToJsonString()}";

        // the properties of the item under the names of the fields (field mapping); the others keep their name
        private JsonObject Properties(PipeItem item)
        {
            var properties = item.Json["properties"] as JsonObject ?? new JsonObject();
            if (_parameters.FieldMapping.Count == 0)
            {
                return properties;
            }

            var mapped = new JsonObject();
            var sources = new HashSet<string>(_parameters.FieldMapping.Values, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in properties)
            {
                if (!sources.Contains(name))
                {
                    mapped[name] = value?.DeepClone();
                }
            }
            foreach (var (target, source) in _parameters.FieldMapping)
            {
                if (properties.FirstOrDefault(p => p.Key.Equals(source, StringComparison.OrdinalIgnoreCase)) is { Key: not null } property)
                {
                    mapped[target] = property.Value?.DeepClone();
                }
            }
            return mapped;
        }

        private IFeature ToFeature(WriteEntry entry, int oid)
        {
            var item = entry.Item;
            var feature = new Feature { OID = oid };
            foreach (var (name, value) in Properties(item))
            {
                var field = _featureClass.FindField(name);
                if (field is null)
                {
                    if (_parameters.UnknownProperties == GisUnknownProperties.Fail)
                    {
                        throw new PipeException($"The feature class '{_featureClass.Name}' has no field '{name}'");
                    }
                    IgnoredProperties.Add(name);
                    continue;
                }
                if (field.name.Equals(_featureClass.IDFieldName, StringComparison.OrdinalIgnoreCase)
                    || field.name.Equals(_featureClass.ShapeFieldName, StringComparison.OrdinalIgnoreCase)
                    || (_writeFields is not null && !_writeFields.Contains(field.name)))
                {
                    continue;
                }
                feature.Fields.Add(new FieldValue(field.name, GisGeoJson.ToFieldValue(value)));
            }

            // a feature of a set brings its geometry as WKB, no GeoJSON in between
            var geometry = _parameters.WriteGeometry == GisWriteGeometry.Never ? null
                : entry.Feature is { } setFeature ? setFeature.GViewGeometry()
                : GisGeoJson.ToGeometry(item.Json["geometry"]);
            if (geometry is null && _parameters.WriteGeometry == GisWriteGeometry.Always)
            {
                throw new PipeException("The item has no geometry");
            }
            if (geometry is not null)
            {
                var itemSrs = GisSpatialReferences.ToEpsg(item.Json["srs"])
                    ?? (_parameters.ItemSrs > 0 ? _parameters.ItemSrs : _classSrs);
                feature.Shape = GisSpatialReferences.Project(geometry, itemSrs, _classSrs);
                Envelope = GisSpatialIndex.Union(Envelope, feature.Shape);
            }

            return feature;
        }

        private void Check(bool succeeded, string operation)
        {
            if (!succeeded)
            {
                throw new PipeException($"Can't {operation} features of '{_featureClass.Name}': {_updater.LastErrorMessage}");
            }
        }
    }
}

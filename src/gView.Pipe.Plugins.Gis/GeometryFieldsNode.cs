using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using gView.Pipe.Abstraction.Workflows;
using gView.Pipe.Plugins.Gis.FeatureSets;
using SpatialNET;
using SpatialNET.IO;
using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

public enum GisGeometryFieldsOperation
{
    [PipeEnumValue("A point from two number fields, e.g. lon and lat of a CSV file", Label = "Point from X/Y")]
    PointFromXY,

    [PipeEnumValue("The geometry from a field with WKT, e.g. POINT (16.37 48.21) from a SQL query; EWKT with SRID= sets the srs", Label = "From WKT")]
    FromWkt,

    [PipeEnumValue("The geometry from a field with WKB as hex or Base64, as SQL tools give it; EWKB with an SRID sets the srs", Label = "From WKB")]
    FromWkb,

    [PipeEnumValue("The coordinates of a point into two fields, e.g. x and y for a CSV file; other geometries need Centroid first", Label = "To X/Y")]
    ToXY,

    [PipeEnumValue("The geometry as WKT into a field, e.g. for a table without spatial types", Label = "To WKT")]
    ToWkt,

    [PipeEnumValue("The geometry as WKB in hex into a field", Label = "To WKB (hex)")]
    ToWkb
}

public sealed class GeometryFieldsParameters
{
    [PipeParameter(Label = "Operation", Order = 1, Expressions = false, Description = "Make the geometry from fields, or write it into fields")]
    public GisGeometryFieldsOperation Operation { get; set; } = GisGeometryFieldsOperation.PointFromXY;

    [PipeParameter(Label = "X field", Order = 2, Expressions = false, Placeholder = "x", ShowWhen = nameof(Operation), ShowWhenValues = ["pointFromXY", "toXY"],
        Description = "Field with the X coordinate (easting or longitude), e.g. lon or rechtswert")]
    public string XField { get; set; } = "x";

    [PipeParameter(Label = "Y field", Order = 3, Expressions = false, Placeholder = "y", ShowWhen = nameof(Operation), ShowWhenValues = ["pointFromXY", "toXY"],
        Description = "Field with the Y coordinate (northing or latitude), e.g. lat or hochwert")]
    public string YField { get; set; } = "y";

    [PipeParameter(Label = "Field", Order = 4, Expressions = false, Placeholder = "wkt", ShowWhen = nameof(Operation), ShowWhenValues = ["fromWkt", "fromWkb", "toWkt", "toWkb"],
        Description = "Field with the WKT or WKB, e.g. shape_wkt; empty is wkt or wkb")]
    public string Field { get; set; } = "";

    [PipeParameter(Label = "Srs", Order = 5, ShowWhen = nameof(Operation), ShowWhenValues = ["pointFromXY", "fromWkt", "fromWkb"],
        Description = "EPSG code of the coordinates, e.g. 4326 for longitude and latitude or 31256; an SRID in EWKT or EWKB wins, empty keeps the srs of the item")]
    public JsonNode? Srs { get; set; }

    [PipeParameter(Label = "Remove source fields", Order = 6, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["pointFromXY", "fromWkt", "fromWkb"],
        Description = "Leaves out the X and Y, WKT or WKB fields once the geometry is made of them")]
    public bool RemoveSourceFields { get; set; }

    [PipeParameter(Label = "Flatten", Order = 7, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["toXY", "toWkt", "toWkb"],
        Description = "The properties become the item, e.g. plain columns for Convert to File or SQL; off keeps the feature and adds the fields to its properties")]
    public bool Flatten { get; set; } = true;

    [PipeParameter(Label = "Keep geometry", Order = 8, Expressions = false, ShowWhen = nameof(Operation), ShowWhenValues = ["toXY", "toWkt", "toWkb"],
        Description = "Keeps the geometry beside the new fields, e.g. to go on with GIS nodes")]
    public bool KeepGeometry { get; set; }
}

/// <summary>Geometry from and to plain fields: the way of CSV, Excel and SQL rows into GIS and back (ADR 0009).</summary>
[PipeNode("bf2fa8ad-7f15-4446-9c9d-3d26693861cc", "Geometry Fields",
    Category = "GIS",
    Description = "Makes the geometry of each item from fields (X/Y, WKT or WKB), e.g. points from the columns of a CSV file, "
                  + "or writes it into fields, e.g. WKT for a table without spatial types. Plain items become features and back.")]
[PipeNodeExamples]
public sealed class GeometryFieldsNode : IPipeNode<GeometryFieldsParameters>
{
    /// <summary>What becomes of one item: a feature, or a plain object with the new fields.</summary>
    private readonly record struct Result(JsonObject Json, IGeometry2D? Geometry, bool IsFeature);

    public async Task<PipeNodeResult> ExecuteAsync(IPipeNodeContext context, CancellationToken cancellationToken)
    {
        var input = GisFeatureSets.Input(context);
        if (input.IsSets)
        {
            return await ExecuteOnSetsAsync(context, input, cancellationToken);
        }

        var output = new List<PipeItem>();
        var errors = new List<PipeItem>();
        for (var i = 0; i < input.Items.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = input.Items[i];
            Result result;
            try
            {
                var parameters = context.GetParameters<GeometryFieldsParameters>(item, i);
                result = Process(item.Json, IsTo(parameters) ? GisSpatial.Geometry(item) : null, parameters, i);
            }
            catch (PipeException ex) when (context.ErrorMode != PipeNodeErrorMode.Stop)
            {
                if (context.ErrorMode == PipeNodeErrorMode.ErrorOutput)
                {
                    var failed = item.Clone();
                    failed.Json["error"] = new JsonObject { ["message"] = ex.Message, ["type"] = nameof(PipeException) };
                    errors.Add(failed);
                }
                else
                {
                    output.Add(item);
                }
                continue;
            }

            if (result.IsFeature)
            {
                result.Json["geometry"] = GisSpatial.ToJson(result.Geometry);
            }
            output.Add(new PipeItem(result.Json) { Binary = item.Binary });
        }

        return errors.Count == 0
            ? PipeNodeResult.FromMain(output)
            : PipeNodeResult.FromPorts((PipePorts.Main, output), (PipePorts.Error, errors));
    }

    /// <summary>Record by record from set to set (gview-pipe ADR 0049): features, or plain records for the To operations with Flatten.</summary>
    static private async Task<PipeNodeResult> ExecuteOnSetsAsync(IPipeNodeContext context, GisInput input, CancellationToken cancellationToken)
    {
        var sets = GisFeatureSets.Sets(context);
        var progress = new GisProgress(context, "processed").CountInBackground(input.Items, cancellationToken);
        await using var ports = new GisSetPorts(context);
        await foreach (var record in sets.ReadAsync(context, input.Items, cancellationToken))
        {
            progress.Step();
            try
            {
                var item = new PipeItem(record.Json);
                var parameters = sets.GetParameters<GeometryFieldsParameters>(context, record, item);
                IGeometry2D? geometry = null;
                if (IsTo(parameters))
                {
                    var feature = GisFeature.FromRecord(record);
                    geometry = feature.Geometry();
                    item = feature.ToItem(withGeometry: false);
                }
                var result = Process(item.Json, geometry, parameters, record.Index);
                if (result.IsFeature)
                {
                    result.Json["geometry"] = null;
                    await ports.AddAsync(PipePorts.Main, GisFeature.FromItem(new PipeItem(result.Json), result.Geometry, useGeometry: true), cancellationToken);
                }
                else
                {
                    // a kept geometry goes as WKB beside the fields, as in every set of the GIS nodes
                    result.Json.Remove("geometry");
                    var plain = new PipeRecord(result.Json);
                    if (result.Geometry is not null && GisFeature.ToWkb(result.Geometry) is { } wkb)
                    {
                        plain.Binary[GisFeatureSets.GeometryField] = new PipeRecordBinary(GisFeatureSets.WkbType, wkb);
                    }
                    await ports.AddAsync(PipePorts.Main, plain, cancellationToken);
                }
            }
            catch (PipeException ex)
            {
                await ports.FailAsync(record, ex, cancellationToken);
            }
        }
        progress.Done();
        return await ports.CompleteAsync(cancellationToken);
    }

    static private bool IsTo(GeometryFieldsParameters parameters)
        => parameters.Operation is GisGeometryFieldsOperation.ToXY or GisGeometryFieldsOperation.ToWkt or GisGeometryFieldsOperation.ToWkb;

    static private Result Process(JsonObject json, IGeometry2D? geometry, GeometryFieldsParameters parameters, long index)
        => IsTo(parameters) ? To(json, geometry, parameters) : From(json, parameters, index);

    #region from fields

    static private Result From(JsonObject json, GeometryFieldsParameters parameters, long index)
    {
        var isFeature = json["properties"] is JsonObject;
        var properties = (JsonObject)(isFeature ? json["properties"]! : json).DeepClone();
        if (!isFeature)
        {
            properties.Remove("geometry");
            properties.Remove("srs");
        }

        int? srid = null;
        IGeometry2D? geometry;
        string[] sourceFields;
        switch (parameters.Operation)
        {
            case GisGeometryFieldsOperation.PointFromXY:
                sourceFields = [parameters.XField.Trim(), parameters.YField.Trim()];
                var x = Coordinate(properties[sourceFields[0]], sourceFields[0], index);
                var y = Coordinate(properties[sourceFields[1]], sourceFields[1], index);
                geometry = x is null || y is null ? null : GisSpatial.Point(new Coordinate(x.Value, y.Value));
                break;

            case GisGeometryFieldsOperation.FromWkt:
                sourceFields = [FieldName(parameters, "wkt")];
                (geometry, srid) = FromWkt(Text(properties[sourceFields[0]]), sourceFields[0], index);
                break;

            default:
                sourceFields = [FieldName(parameters, "wkb")];
                (geometry, srid) = FromWkb(Text(properties[sourceFields[0]]), sourceFields[0], index);
                break;
        }

        if (parameters.RemoveSourceFields)
        {
            foreach (var field in sourceFields)
            {
                properties.Remove(field);
            }
        }

        var srs = srid ?? GisSpatialReferences.ToEpsg(parameters.Srs) ?? GisSpatialReferences.ToEpsg(json["srs"]);
        return new Result(new JsonObject
        {
            ["type"] = "Feature",
            ["id"] = isFeature ? json["id"]?.DeepClone() : null,
            ["geometry"] = null,
            ["properties"] = properties,
            ["srs"] = srs
        }, geometry, IsFeature: true);
    }

    static private string FieldName(GeometryFieldsParameters parameters, string fallback)
        => string.IsNullOrWhiteSpace(parameters.Field) ? fallback : parameters.Field.Trim();

    static private string? Text(JsonNode? value)
        => value is null ? null : value is JsonValue v && v.TryGetValue<string>(out var text) ? text.Trim() : value.ToJsonString();

    /// <summary>A coordinate of a number or text; a decimal comma is taken when the text has no point. Empty is null.</summary>
    static private double? Coordinate(JsonNode? value, string field, long index)
    {
        if (value is JsonValue number && number.GetValueKind() == JsonValueKind.Number)
        {
            // the text of the number: GetValue<double> fails on an int that a node put there
            return double.Parse(number.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        var text = Text(value);
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }
        var normalized = text.Contains('.') ? text : text.Replace(',', '.');
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) && double.IsFinite(parsed)
            ? parsed
            : throw new PipeException($"Item {index + 1:N0}: '{text}' in {field} is not a number");
    }

    static private (IGeometry2D?, int?) FromWkt(string? text, string field, long index)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (null, null);
        }
        int? srid = null;
        if (text.StartsWith("SRID=", StringComparison.OrdinalIgnoreCase) && text.IndexOf(';') is var semicolon and > 0)
        {
            srid = GisSpatialReferences.ToEpsg(text[5..semicolon]);
            text = text[(semicolon + 1)..];
        }
        try
        {
            var geometry = Wkt.Read(text, GisSpatial.Factory);
            return (GisSpatial.IsEmpty(geometry) ? null : geometry, srid);
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or ArgumentException)
        {
            throw new PipeException($"Item {index + 1:N0}: {field} is no WKT ({ex.Message}): {Shorten(text)}");
        }
    }

    static private (IGeometry2D?, int?) FromWkb(string? text, string field, long index)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (null, null);
        }
        byte[] wkb;
        try
        {
            var hex = text.StartsWith("\\x", StringComparison.Ordinal) || text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? text[2..] : text;
            wkb = hex.Length % 2 == 0 && hex.All(char.IsAsciiHexDigit) ? Convert.FromHexString(hex) : Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            throw new PipeException($"Item {index + 1:N0}: {field} is neither hex nor Base64: {Shorten(text)}");
        }

        try
        {
            var geometry = Wkb.Read(wkb, GisSpatial.Factory);
            return (GisSpatial.IsEmpty(geometry) ? null : geometry, Srid(wkb));
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException or ArgumentException or IndexOutOfRangeException)
        {
            throw new PipeException($"Item {index + 1:N0}: {field} is no WKB ({ex.Message})");
        }
    }

    /// <summary>The SRID in the header of EWKB, which SpatialNET reads past.</summary>
    static private int? Srid(byte[] wkb)
    {
        if (wkb.Length < 9)
        {
            return null;
        }
        var littleEndian = wkb[0] == 1;
        var type = littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(wkb.AsSpan(1)) : BinaryPrimitives.ReadUInt32BigEndian(wkb.AsSpan(1));
        if ((type & 0x20000000) == 0)
        {
            return null;
        }
        var srid = littleEndian ? BinaryPrimitives.ReadInt32LittleEndian(wkb.AsSpan(5)) : BinaryPrimitives.ReadInt32BigEndian(wkb.AsSpan(5));
        return srid > 0 ? srid : null;
    }

    static private string Shorten(string text) => text.Length <= 60 ? text : text[..60] + "…";

    #endregion

    #region to fields

    static private Result To(JsonObject json, IGeometry2D? geometry, GeometryFieldsParameters parameters)
    {
        var isFeature = json["properties"] is JsonObject;
        var fields = (JsonObject)(isFeature ? json["properties"]! : json).DeepClone();
        if (!isFeature)
        {
            fields.Remove("geometry");
        }

        switch (parameters.Operation)
        {
            case GisGeometryFieldsOperation.ToXY:
                if (geometry is not null and not IPoint2D)
                {
                    throw new PipeException("To X/Y needs points; use Centroid or Point on surface of the Geometry node first");
                }
                var point = geometry as IPoint2D;
                fields[parameters.XField.Trim()] = point?.X;
                fields[parameters.YField.Trim()] = point?.Y;
                break;

            case GisGeometryFieldsOperation.ToWkt:
                fields[FieldName(parameters, "wkt")] = geometry?.ToWkt();
                break;

            default:
                fields[FieldName(parameters, "wkb")] = geometry is null ? null : Convert.ToHexString(GisFeature.ToWkb(geometry)!);
                break;
        }

        var kept = parameters.KeepGeometry ? geometry : null;
        if (parameters.Flatten)
        {
            if (kept is not null)
            {
                fields["geometry"] = GisSpatial.ToJson(kept);
            }
            return new Result(fields, kept, IsFeature: false);
        }
        return new Result(new JsonObject
        {
            ["type"] = "Feature",
            ["id"] = isFeature ? json["id"]?.DeepClone() : null,
            ["geometry"] = null,
            ["properties"] = fields,
            ["srs"] = json["srs"]?.DeepClone()
        }, kept, IsFeature: true);
    }

    #endregion
}

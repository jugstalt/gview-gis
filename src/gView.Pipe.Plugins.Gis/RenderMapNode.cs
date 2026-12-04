using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using Microsoft.Extensions.Logging;
using SpatialNET;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

public enum GisMapExtent
{
    [PipeEnumValue("One map per item, around its geometry, e.g. a plan for every parcel", Label = "Per item")]
    PerItem,

    [PipeEnumValue("One map around all items, e.g. an overview of all damage reports of a day", Label = "All items")]
    AllItems,

    [PipeEnumValue("One map of a fixed box (Bbox), e.g. the town; the items are only highlighted", Label = "Fixed box")]
    Fixed
}

public enum GisMapFormat
{
    [PipeEnumValue("PNG image, e.g. map.png; can be transparent")]
    Png,

    [PipeEnumValue("JPEG image, e.g. map.jpg; smaller for aerial images", Label = "JPEG")]
    Jpg,

    [PipeEnumValue("A one-page PDF with the map as JPEG and a title, e.g. for a mail", Label = "PDF")]
    Pdf
}

public enum GisMapHighlight
{
    [PipeEnumValue("Nothing is highlighted")]
    None,

    [PipeEnumValue("The geometries of the items are drawn over the map, e.g. the parcel of a request")]
    Geometries,

    [PipeEnumValue("Features of a layer of the service are highlighted by object id, with the symbol of the server", Label = "Object ids")]
    ObjectIds
}

public sealed class RenderMapParameters
{
    [Required, PipeCredential(GisServerCredential.TypeId)]
    [PipeParameter(Label = "Server", Order = 1, Expressions = false, Description = "gView Server credential: the server that renders the map")]
    public string? CredentialId { get; set; }

    [Required, PipeParameter(Label = "Service", Order = 2, Placeholder = "basemap",
        Description = "The map service, with its folder if it has one, e.g. basemap or cadastre/parcels")]
    public string Service { get; set; } = "";

    [PipeParameter(Label = "Layers", Order = 3, Placeholder = "0,3,7",
        Description = "Ids of the layers to show, comma separated, e.g. 0,3,7; empty shows the layers visible in the service")]
    public string Layers { get; set; } = "";

    [PipeParameter(Label = "Extent", Order = 4, Expressions = false,
        Description = "What the map shows: a map per item, one around all items or a fixed box")]
    public GisMapExtent Extent { get; set; } = GisMapExtent.PerItem;

    [PipeParameter(Label = "Bbox", Order = 5, ShowWhen = nameof(Extent), ShowWhenValues = ["fixed"], Placeholder = "-30000,200000,-20000,210000",
        Description = "The box of the map in the srs of the map: minx,miny,maxx,maxy, e.g. -30000,200000,-20000,210000")]
    public string Bbox { get; set; } = "";

    [PipeParameter(Label = "Margin (%)", Order = 6, ShowWhen = nameof(Extent), ShowWhenValues = ["perItem", "allItems"],
        Description = "Space around the geometries, in percent of their size, e.g. 10 so a parcel doesn't touch the edge")]
    [Range(0, 1000)]
    public double Margin { get; set; } = 10;

    [PipeParameter(Label = "Point scale", Order = 7, ShowWhen = nameof(Extent), ShowWhenValues = ["perItem", "allItems"],
        Description = "Scale denominator of a map around a point (or a geometry without size), e.g. 1000 for 1:1000")]
    [Range(1, 1e9)]
    public double PointScale { get; set; } = 1000;

    [PipeParameter(Label = "Srs", Order = 8, Placeholder = "31256",
        Description = "EPSG code of the map, e.g. 31256; the geometries are projected to it. Empty: the srs of the items")]
    public int? Srs { get; set; }

    [PipeParameter(Label = "Width (px)", Order = 9, Description = "Width of the image in pixels, e.g. 1200")]
    [Range(16, 8192)]
    public int Width { get; set; } = 1200;

    [PipeParameter(Label = "Height (px)", Order = 10, Description = "Height of the image in pixels, e.g. 800")]
    [Range(16, 8192)]
    public int Height { get; set; } = 800;

    [PipeParameter(Label = "Dpi", Order = 11,
        Description = "Resolution of the image, e.g. 150 for print; symbols and labels grow with it, the PDF page is width / dpi inches wide")]
    [Range(24, 1200)]
    public double Dpi { get; set; } = 96;

    [PipeParameter(Label = "Format", Order = 12, Expressions = false, Description = "PNG, JPEG or a one-page PDF")]
    public GisMapFormat Format { get; set; } = GisMapFormat.Png;

    [PipeParameter(Label = "Transparent", Order = 13, Expressions = false, ShowWhen = nameof(Format), ShowWhenValues = ["png"],
        Description = "The background of the map stays transparent, e.g. for an overlay")]
    public bool Transparent { get; set; }

    [PipeParameter(Label = "Title", Order = 14, ShowWhen = nameof(Format), ShowWhenValues = ["pdf"], Placeholder = "Parcel {{ $json.properties.number }}",
        Description = "Text above the map in the PDF, e.g. Parcel {{ $json.properties.number }}; empty: no title")]
    public string Title { get; set; } = "";

    [PipeParameter(Label = "Highlight", Order = 15, Expressions = false,
        Description = "What stands out on the map: the geometries of the items, features of a layer by object id, or nothing")]
    public GisMapHighlight Highlight { get; set; } = GisMapHighlight.Geometries;

    [PipeParameter(Label = "Highlight layer", Order = 16, ShowWhen = nameof(Highlight), ShowWhenValues = ["objectIds"], Placeholder = "3",
        Description = "Id of the layer whose features are highlighted, e.g. 3")]
    public string HighlightLayer { get; set; } = "";

    [PipeParameter(Label = "Object id", Order = 17, ShowWhen = nameof(Highlight), ShowWhenValues = ["objectIds"], Placeholder = "{{ $json.id }}",
        Description = "The object id of each item in the highlight layer, e.g. {{ $json.id }} or {{ $json.properties.OBJECTID }}")]
    public string ObjectId { get; set; } = "{{ $json.id }}";

    [PipeParameter(Label = "Layer filters", Order = 18, Advanced = true, Multiline = true, Placeholder = "3=STATUS='open'",
        Description = "A where clause per layer, one per line as layer id=clause, e.g. 3=STATUS='open'; only these features of the layer are drawn")]
    public string LayerFilters { get; set; } = "";

    [PipeParameter(Label = "Binary property", Order = 19, Expressions = false, Advanced = true,
        Description = "Name of the attachment that holds the map, e.g. map")]
    public string BinaryProperty { get; set; } = "map";

    [PipeParameter(Label = "File name", Order = 20, Advanced = true, Placeholder = "parcel-{{ $json.id }}",
        Description = "Name of the file without extension, e.g. parcel-{{ $json.id }}; empty: map-1, map-2 and so on")]
    public string FileName { get; set; } = "";
}

[PipeNode("3d8b51f2-7a4c-4e96-b0d3-58c1e6f92a74", "Render Map",
    Category = "GIS",
    Description = "Asks gView Server for a map around the geometries of the items (or a fixed box) and attaches it as PNG, JPEG or PDF, "
                  + "with the items highlighted; e.g. a plan of every parcel for a mail. Pipe renders nothing itself.")]
[PipeNodeExamples]
public sealed class RenderMapNode(IGisServerConnector connector) : IPipeNode<RenderMapParameters>
{
    public const int MaxHighlightFeatures = 1000;
    public const int MaxHighlightVertices = 100_000;

    public async Task<PipeNodeResult> ExecuteAsync(IPipeNodeContext context, CancellationToken cancellationToken)
    {
        var items = context.GetInput();
        var first = context.GetParameters<RenderMapParameters>(items.Count > 0 ? items[0] : null);
        if (string.IsNullOrEmpty(first.CredentialId))
        {
            throw new PipeException("Select a gView Server");
        }
        var credential = await context.GetCredentialAsync<GisServerCredential>(first.CredentialId, cancellationToken);

        if (first.Extent == GisMapExtent.PerItem)
        {
            var output = new List<PipeItem>();
            for (var i = 0; i < items.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                context.ReportProgress(new PipeNodeProgress(i, items.Count, $"Map {i + 1:N0} of {items.Count:N0}"));
                var parameters = context.GetParameters<RenderMapParameters>(items[i], i);
                var map = await RenderAsync(context, credential, parameters, [(items[i], i)], i, cancellationToken);
                var result = items[i].Clone();
                if (map is null)
                {
                    context.Logger.LogWarning("Item {Index} has no geometry: no map", i);
                }
                else
                {
                    result.Binary[BinaryName(parameters)] = map;
                }
                output.Add(result);
            }
            return PipeNodeResult.FromMain(output);
        }

        var all = items.Select((item, i) => (item, i)).ToList();
        var single = await RenderAsync(context, credential, first, all, 0, cancellationToken)
                     ?? throw new PipeException("The items have no geometry: no extent for the map; use a fixed box");
        var item = new PipeItem(new JsonObject { ["count"] = items.Count, ["fileName"] = single.FileName });
        item.Binary[BinaryName(first)] = single;
        return PipeNodeResult.FromMain([item]);
    }

    private async Task<PipeBinaryRef?> RenderAsync(IPipeNodeContext context, GisServerCredential credential, RenderMapParameters parameters,
        IReadOnlyList<(PipeItem Item, int Index)> items, int index, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(parameters.Service))
        {
            throw new PipeException("Enter the map service, e.g. basemap");
        }
        var srs = parameters.Srs ?? items.Select(i => GisSpatial.Srs(i.Item)).FirstOrDefault(s => s is not null)
                  ?? throw new PipeException("The map needs an srs: the items have none, enter one");

        // the geometries in the srs of the map
        var geometries = new List<IGeometry2D>();
        foreach (var (item, _) in items)
        {
            if (GisSpatial.Geometry(item) is not { } geometry || GisSpatial.IsEmpty(geometry))
            {
                continue;
            }
            var from = GisSpatial.Srs(item) ?? srs;
            geometries.Add(from == srs ? geometry : GisSpatialReferences.Project2D(geometry, from, srs)
                ?? throw new PipeException($"The geometry can't be projected from EPSG:{from} to EPSG:{srs}"));
        }

        var geographic = GisSpatialReferences.FromEpsg(srs).SpatialParameters.IsGeographic;
        double[] bbox;
        if (parameters.Extent == GisMapExtent.Fixed)
        {
            bbox = Box(parameters.Bbox);
        }
        else if (geometries.Count == 0)
        {
            return null;
        }
        else
        {
            bbox = Fit(Envelope(geometries), parameters, geographic);
        }

        var request = new GisMapRequest
        {
            Layers = Split(parameters.Layers),
            Bbox = bbox,
            Srs = srs,
            Width = parameters.Width,
            Height = parameters.Height,
            Dpi = parameters.Dpi,
            Format = parameters.Format == GisMapFormat.Png ? "png" : "jpg",
            Transparent = parameters.Format == GisMapFormat.Png && parameters.Transparent,
            HighlightGeometries = parameters.Highlight == GisMapHighlight.Geometries ? HighlightGeometries(geometries) : null,
            Highlight = parameters.Highlight == GisMapHighlight.ObjectIds ? ObjectIds(context, parameters, items) : null,
            LayerDefs = LayerFilters(parameters.LayerFilters)
        };

        var (image, contentType) = await connector.GetMapAsync(credential, parameters.Service.Trim(), request, cancellationToken);
        var name = string.IsNullOrWhiteSpace(parameters.FileName) ? $"map-{index + 1}" : Path.GetFileNameWithoutExtension(parameters.FileName.Trim());
        if (parameters.Format == GisMapFormat.Pdf)
        {
            var pdf = GisPdf.FromJpeg(image, parameters.Dpi, parameters.Title);
            return await context.BinaryStore.StoreAsync(new MemoryStream(pdf), name + ".pdf", "application/pdf", cancellationToken);
        }
        var jpeg = parameters.Format == GisMapFormat.Jpg;
        return await context.BinaryStore.StoreAsync(new MemoryStream(image), name + (jpeg ? ".jpg" : ".png"),
            contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? contentType : jpeg ? "image/jpeg" : "image/png", cancellationToken);
    }

    static private string BinaryName(RenderMapParameters parameters)
        => string.IsNullOrWhiteSpace(parameters.BinaryProperty) ? "map" : parameters.BinaryProperty.Trim();

    /// <summary>The envelope widened by the margin, a point at the point scale, then stretched to the aspect of the image.</summary>
    static internal double[] Fit(double[] envelope, RenderMapParameters parameters, bool geographic)
    {
        double cx = (envelope[0] + envelope[2]) / 2, cy = (envelope[1] + envelope[3]) / 2;
        double w = envelope[2] - envelope[0], h = envelope[3] - envelope[1];
        if (w <= 0 && h <= 0)
        {
            // the width of the image on the ground: pixels / dpi inches at the scale
            w = parameters.Width / parameters.Dpi * 0.0254 * parameters.PointScale * (geographic ? 180.0 / Math.PI / 6378137.0 : 1.0);
            h = w * parameters.Height / parameters.Width;
        }
        else
        {
            w *= 1 + 2 * parameters.Margin / 100;
            h *= 1 + 2 * parameters.Margin / 100;
        }
        var aspect = (double)parameters.Width / parameters.Height;
        if (w / Math.Max(h, double.Epsilon) > aspect)
        {
            h = w / aspect;
        }
        else
        {
            w = h * aspect;
        }
        return [cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2];
    }

    static private double[] Envelope(IEnumerable<IGeometry2D> geometries)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var geometry in geometries)
        {
            var e = geometry.Envelope();
            if (e.IsEmpty)
            {
                continue;
            }
            minX = Math.Min(minX, e.MinX); minY = Math.Min(minY, e.MinY);
            maxX = Math.Max(maxX, e.MaxX); maxY = Math.Max(maxY, e.MaxY);
        }
        return [minX, minY, maxX, maxY];
    }

    static internal double[] Box(string text)
    {
        var parts = (text ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries);
        var values = new double[4];
        if (parts.Length != 4 || parts.Where((p, i) => !double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out values[i])).Any()
            || values[2] <= values[0] || values[3] <= values[1])
        {
            throw new PipeException($"The bbox must be minx,miny,maxx,maxy with max greater than min, e.g. -30000,200000,-20000,210000: '{text}'");
        }
        return values;
    }

    // checked here, before the server would refuse the request (ADR 0013)
    static private IReadOnlyList<JsonObject>? HighlightGeometries(List<IGeometry2D> geometries)
    {
        if (geometries.Count == 0)
        {
            return null;
        }
        if (geometries.Count > MaxHighlightFeatures)
        {
            throw new PipeException($"{geometries.Count:N0} geometries to highlight: at most {MaxHighlightFeatures:N0} go into one map; highlight object ids instead");
        }
        var vertices = geometries.Sum(g => (long)GisSpatial.Coordinates(g).Count());
        if (vertices > MaxHighlightVertices)
        {
            throw new PipeException($"The geometries to highlight have {vertices:N0} vertices: at most {MaxHighlightVertices:N0} go into one map; simplify them (Geometry) or highlight object ids");
        }
        return geometries.Select(g => (JsonObject)GisSpatial.ToJson(g)!).ToList();
    }

    static private IReadOnlyDictionary<string, int[]>? ObjectIds(IPipeNodeContext context, RenderMapParameters parameters, IReadOnlyList<(PipeItem Item, int Index)> items)
    {
        if (string.IsNullOrWhiteSpace(parameters.HighlightLayer))
        {
            throw new PipeException("Enter the highlight layer, the id of the layer whose features are highlighted");
        }
        var ids = new List<int>();
        foreach (var (item, index) in items)
        {
            var value = context.Evaluate(parameters.ObjectId, item, index);
            if (value is JsonValue v && (v.TryGetValue<int>(out var id) || int.TryParse(v.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id)))
            {
                ids.Add(id);
            }
            else if (value is not null)
            {
                context.Logger.LogWarning("Item {Index}: the object id '{Value}' is no integer", index, value.ToJsonString());
            }
        }
        return ids.Count == 0 ? null : new Dictionary<string, int[]> { [parameters.HighlightLayer.Trim()] = ids.Distinct().ToArray() };
    }

    static internal IReadOnlyDictionary<string, string>? LayerFilters(string text)
    {
        var filters = new Dictionary<string, string>();
        foreach (var line in (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var equals = line.IndexOf('=');
            if (equals <= 0 || equals == line.Length - 1)
            {
                throw new PipeException($"A layer filter is layer id=where clause, e.g. 3=STATUS='open': '{line}'");
            }
            filters[line[..equals].Trim()] = line[(equals + 1)..].Trim();
        }
        return filters.Count == 0 ? null : filters;
    }

    static private IReadOnlyList<string> Split(string text)
        => (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

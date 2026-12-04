namespace gView.GeoJsonService.DTOs;

public class GetMapRequest : BaseRequest
{
    override public string Type { get; set; } = RequestTypes.GetMap;
    public IEnumerable<string> Layers { get; set; } = Array.Empty<string>();
    [System.Text.Json.Serialization.JsonPropertyName("bbox")]
    public BBox BBox { get; set; } = default!;
    public CoordinateReferenceSystem? CRS { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string Format { get; set; } = string.Empty;
    public bool Transparent { get; set; } = false;
    public double? Rotation { get; set; }
    public float? Dpi { get; set; }
    public MapReponseFormat ResponseFormat { get; set; } = MapReponseFormat.Url;

    /// <summary>An extra filter per layer id (SQL whereClause or cql2), on top of the definition query of the layer</summary>
    public IDictionary<string, AttributeFilter>? LayerDefs { get; set; }

    /// <summary>Object ids to highlight per layer id, drawn on top of the map</summary>
    public IDictionary<string, int[]>? Highlight { get; set; }

    /// <summary>
    /// Geometries to highlight, in the CRS of the request, drawn on top of the map with the highlight symbols
    /// (e.g. features made by gView.Pipe that have no object id on the server). At most
    /// <see cref="MaxHighlightFeatures"/> features and <see cref="MaxHighlightVertices"/> vertices.
    /// </summary>
    public FeatureCollection? HighlightFeatures { get; set; }

    public const int MaxHighlightFeatures = 1000;
    public const int MaxHighlightVertices = 100_000;
}



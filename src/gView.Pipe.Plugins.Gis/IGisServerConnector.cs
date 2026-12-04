using gView.Framework.Geometry.Tiling;
using gView.Pipe.Abstraction;
using gView.Server.Clients;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using GeoJson = gView.GeoJsonService.DTOs;

namespace gView.Pipe.Plugins.Gis;

/// <summary>A map of the GeoJSON service of gView Server (ADR 0013).</summary>
public sealed record GisMapRequest
{
    public IReadOnlyList<string> Layers { get; init; } = [];
    public required double[] Bbox { get; init; }
    public required int Srs { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public double Dpi { get; init; } = 96;
    /// <summary><c>png</c> or <c>jpg</c></summary>
    public string Format { get; init; } = "png";
    public bool Transparent { get; init; }
    /// <summary>Object ids per layer id</summary>
    public IReadOnlyDictionary<string, int[]>? Highlight { get; init; }
    /// <summary>GeoJSON geometries in <see cref="Srs"/></summary>
    public IReadOnlyList<JsonObject>? HighlightGeometries { get; init; }
    /// <summary>A where clause per layer id</summary>
    public IReadOnlyDictionary<string, string>? LayerDefs { get; init; }
}

/// <summary>What Seed Tile Cache needs of a tile cache: the grid per srs, scales and formats.</summary>
public sealed record GisTileCache
{
    public required IReadOnlyList<int> EpsgCodes { get; init; }
    /// <summary>Scale denominators, largest first as the server lists them</summary>
    public required IReadOnlyList<double> Scales { get; init; }
    public int TileWidth { get; init; } = 256;
    public int TileHeight { get; init; } = 256;
    public required IReadOnlyDictionary<int, double[]> Extents { get; init; }
    public required IReadOnlyDictionary<int, (double X, double Y)> OriginUpperLeft { get; init; }
    public required IReadOnlyDictionary<int, (double X, double Y)> OriginLowerLeft { get; init; }
    /// <summary>Whether the srs is geographic (degrees): tile sizes are converted from metres</summary>
    public IReadOnlyDictionary<int, bool> Geographic { get; init; } = new Dictionary<int, bool>();
    public bool UpperLeft { get; init; } = true;
    public bool LowerLeft { get; init; }
    public bool Png { get; init; } = true;
    public bool Jpg { get; init; }
    public bool RenderOnTheFly { get; init; }
}

/// <summary>
/// Pipe's way to gView Server (ADR 0013); tests use a fake. One client per credential keeps the token between runs.
/// </summary>
public interface IGisServerConnector
{
    Task<IReadOnlyList<string>> GetServicesAsync(GisServerCredential credential, CancellationToken cancellationToken);

    Task<GisTileCache> GetTileCacheAsync(GisServerCredential credential, string service, CancellationToken cancellationToken);

    Task<(byte[] Image, string ContentType)> GetMapAsync(GisServerCredential credential, string service, GisMapRequest request, CancellationToken cancellationToken);

    /// <summary>A request of the tile service, e.g. <c>tile:render/…</c> or <c>invalidate/…</c>; the answer as text</summary>
    Task<string> TileRequestAsync(GisServerCredential credential, string service, string request, CancellationToken cancellationToken);
}

/// <summary>Over HTTP with <see cref="GViewServerClient"/> of gView.Server.Clients.</summary>
public sealed class GisServerConnector : IGisServerConnector
{
    // per URL, client and secret: the token lives as long as the client; a changed secret gets a new one
    private readonly ConcurrentDictionary<string, GViewServerClient> _clients = new();

    private GViewServerClient Client(GisServerCredential credential)
    {
        var url = credential.CheckedUrl();
        var key = url + "\n" + credential.ClientId + "\n" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(credential.ClientSecret ?? "")));
        var client = _clients.GetOrAdd(key, _ => new GViewServerClient(url, credential.ClientId, credential.ClientSecret));
        client.Timeout = TimeSpan.FromSeconds(credential.TimeoutSeconds > 0 ? credential.TimeoutSeconds : 300);
        return client;
    }

    public Task<IReadOnlyList<string>> GetServicesAsync(GisServerCredential credential, CancellationToken cancellationToken)
        => Wrap(() => Client(credential).GetServicesAsync(cancellationToken));

    public Task<GisTileCache> GetTileCacheAsync(GisServerCredential credential, string service, CancellationToken cancellationToken)
        => Wrap(async () =>
        {
            var metadata = await Client(credential).GetTileServiceMetadataAsync(service, cancellationToken);
            if (!metadata.Use)
            {
                throw new PipeException($"'{service}' has no tile cache (tile service not used)");
            }
            var extents = new Dictionary<int, double[]>();
            var ul = new Dictionary<int, (double, double)>();
            var ll = new Dictionary<int, (double, double)>();
            var geographic = new Dictionary<int, bool>();
            foreach (var epsg in metadata.EPSGCodes)
            {
                if (metadata.GetEPSGEnvelope(epsg) is { } e)
                {
                    extents[epsg] = [e.MinX, e.MinY, e.MaxX, e.MaxY];
                }
                if (metadata.GetOriginUpperLeft(epsg) is { } u)
                {
                    ul[epsg] = (u.X, u.Y);
                }
                if (metadata.GetOriginLowerLeft(epsg) is { } l)
                {
                    ll[epsg] = (l.X, l.Y);
                }
                geographic[epsg] = gView.Framework.Geometry.SpatialReference.FromID($"epsg:{epsg}")?.SpatialParameters.IsGeographic == true;
            }
            return new GisTileCache
            {
                EpsgCodes = metadata.EPSGCodes.ToList(),
                Scales = metadata.Scales.InnerList.ToList(),
                TileWidth = metadata.TileWidth,
                TileHeight = metadata.TileHeight,
                Extents = extents,
                OriginUpperLeft = ul,
                OriginLowerLeft = ll,
                Geographic = geographic,
                UpperLeft = metadata.UpperLeft,
                LowerLeft = metadata.LowerLeft,
                Png = metadata.FormatPng,
                Jpg = metadata.FormatJpg,
                RenderOnTheFly = metadata.RenderTilesOnTheFly
            };
        });

    public Task<(byte[] Image, string ContentType)> GetMapAsync(GisServerCredential credential, string service, GisMapRequest request, CancellationToken cancellationToken)
        => Wrap(() => Client(credential).GetMapAsync(service, new GeoJson.GetMapRequest
        {
            Layers = request.Layers.Count > 0 ? request.Layers.ToArray() : null!,
            BBox = GeoJson.BBox.FromArray(request.Bbox),
            CRS = GeoJson.CoordinateReferenceSystem.CreateByName($"EPSG:{request.Srs}"),
            Width = request.Width,
            Height = request.Height,
            Dpi = (float)request.Dpi,
            Format = request.Format,
            Transparent = request.Transparent,
            Highlight = request.Highlight?.ToDictionary(h => h.Key, h => h.Value),
            LayerDefs = request.LayerDefs?.ToDictionary(d => d.Key, d => new GeoJson.AttributeFilter { WhereClause = d.Value })
        }, request.HighlightGeometries, cancellationToken));

    public Task<string> TileRequestAsync(GisServerCredential credential, string service, string request, CancellationToken cancellationToken)
        => Wrap(() => Client(credential).TileRequestAsync(service, request, cancellationToken));

    // errors of the server become node errors with the server's message
    static private async Task<T> Wrap<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (GViewServerException ex)
        {
            throw new PipeException(ex.Message);
        }
    }
}

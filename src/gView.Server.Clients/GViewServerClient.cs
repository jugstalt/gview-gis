#nullable enable

using gView.Framework.IO;
using gView.Framework.Metadata;
using gView.GeoJsonService;
using gView.GeoJsonService.DTOs;
using gView.Server.Clients.Extensions;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace gView.Server.Clients;

/// <summary>
/// A client of a gView Server with a client id and secret (ADR 0013): gets a token from the GeoJSON service
/// (<c>geojsonservice/v1/token</c>) and keeps it until a minute before it expires; a 401 gets one new token and one
/// retry. Without a client id the requests go out without a token (services without access rules).
/// </summary>
public class GViewServerClient
{
    /// <summary>The interpreter of the tile service (MapRequest/{guid}/{service})</summary>
    public const string TileServiceInterpreter = "ED770739-12FA-40d7-8EF9-38FE9299564A";

    private static readonly HttpClient SharedHttpClient = new() { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    private readonly string _server;
    private readonly string? _clientId;
    private readonly string? _clientSecret;
    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _tokenLock = new(1, 1);
    private string? _token;
    private DateTime _tokenExpires;

    public GViewServerClient(string server, string? clientId = null, string? clientSecret = null, TimeSpan? timeout = null, HttpClient? httpClient = null)
    {
        if (String.IsNullOrWhiteSpace(server))
        {
            throw new ArgumentException("The URL of the gView Server is missing");
        }
        _server = server.Trim().TrimEnd('/');
        _clientId = String.IsNullOrWhiteSpace(clientId) ? null : clientId;
        _clientSecret = clientSecret;
        _httpClient = httpClient ?? SharedHttpClient;
        Timeout = timeout ?? TimeSpan.FromMinutes(5);
    }

    public string Server => _server;

    /// <summary>Per request, rendering a compact bundle takes long</summary>
    public TimeSpan Timeout { get; set; }

    #region Token

    async public Task<string?> GetTokenAsync(bool renew = false, CancellationToken cancellationToken = default)
    {
        if (_clientId is null)
        {
            return null;
        }

        await _tokenLock.WaitAsync(cancellationToken);
        try
        {
            if (!renew && _token is not null && DateTime.UtcNow < _tokenExpires)
            {
                return _token;
            }

            // POST with a form: the secret never goes into a URL (logs, proxies)
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{_server}/geojsonservice/v1/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["clientId"] = _clientId,
                    ["clientSecret"] = _clientSecret ?? ""
                })
            };
            using var response = await SendRawAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                throw new GViewServerException($"gView Server refused the client '{_clientId}': {ErrorMessage(body) ?? response.StatusCode.ToString()}", (int)response.StatusCode);
            }

            var token = JsonSerializer.Deserialize<GetTokenResponse>(body)
                        ?? throw new GViewServerException("gView Server answered the token request with nothing", 502);
            if (String.IsNullOrEmpty(token.access_token))
            {
                throw new GViewServerException($"gView Server gave no token for the client '{_clientId}': {ErrorMessage(body)}", 401);
            }

            _token = token.access_token;
            // a minute early, so a token never expires between check and request
            _tokenExpires = DateTime.UtcNow.AddSeconds(Math.Max(0, (token.expires_in > 0 ? token.expires_in : 3600) - 60));
            return _token;
        }
        finally
        {
            _tokenLock.Release();
        }
    }

    #endregion

    #region Requests

    /// <summary>The services the client may see, with folders, e.g. <c>folder/parcels</c></summary>
    async public Task<IReadOnlyList<string>> GetServicesAsync(CancellationToken cancellationToken = default)
    {
        var body = await GetStringAsync("geojsonservice/v1/services", cancellationToken);
        var services = JsonSerializer.Deserialize<GetServicesResponse>(body, GeoJsonSerializer.JsonDeserializerOptions);
        return services?.Services?.ToList() ?? [];
    }

    async public Task<TileServiceMetadata> GetTileServiceMetadataAsync(string service, CancellationToken cancellationToken = default)
    {
        var url = _server.ToWmtsUrl(service, "GetMetadata");
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, url), cancellationToken);
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new GViewServerException($"gView Server: no tile cache metadata for '{service}' ({(int)response.StatusCode})", (int)response.StatusCode);
        }

        try
        {
            var xmlStream = new XmlStream("WmtsMetadata");
            xmlStream.ReadStream(new System.IO.MemoryStream(bytes));
            return xmlStream.Load("TileServiceMetadata") as TileServiceMetadata
                   ?? throw new GViewServerException($"'{service}' is no tile service of gView Server", 404);
        }
        catch (GViewServerException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new GViewServerException($"'{service}' is no tile service of gView Server: {ex.Message}", 404);
        }
    }

    /// <summary>
    /// A map image of the GeoJSON service. <paramref name="highlightGeometries"/> are GeoJSON geometries in the CRS
    /// of the request (<c>highlightFeatures</c>, a gView Server of ADR 0013 or later).
    /// </summary>
    async public Task<(byte[] Image, string ContentType)> GetMapAsync(string service, GetMapRequest map, IEnumerable<JsonObject>? highlightGeometries = null, CancellationToken cancellationToken = default)
    {
        map.ResponseFormat = MapReponseFormat.Image;
        var json = JsonNode.Parse(GeoJsonSerializer.Serialize(map))!.AsObject();
        var features = highlightGeometries?.Select(g => (JsonNode?)new JsonObject
        {
            ["type"] = "Feature",
            ["geometry"] = g.DeepClone(),
            ["properties"] = new JsonObject()
        }).ToArray();
        if (features is { Length: > 0 })
        {
            json["highlightFeatures"] = new JsonObject { ["type"] = "FeatureCollection", ["features"] = new JsonArray(features) };
        }
        var body = json.ToJsonString();

        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, $"{_server}/geojsonservice/v1/services/{service}/map")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        }, cancellationToken);

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var contentType = response.Content.Headers.ContentType?.MediaType ?? "";
        if (!response.IsSuccessStatusCode || contentType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            var text = Encoding.UTF8.GetString(bytes);
            throw new GViewServerException($"gView Server can't render a map of '{service}': {ErrorMessage(text) ?? response.StatusCode.ToString()}",
                response.IsSuccessStatusCode ? 400 : (int)response.StatusCode);
        }
        return (bytes, contentType);
    }

    /// <summary>A request of the tile service, e.g. <c>tile:render/compact/ul/31256/1000/0/0.png</c> or <c>invalidate/…</c></summary>
    async public Task<string> TileRequestAsync(string service, string request, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Post, $"{_server}/MapRequest/{TileServiceInterpreter}/{service}")
        {
            Content = new StringContent(request, Encoding.UTF8, "text/plain")
        }, cancellationToken);

        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new GViewServerException($"gView Server refused '{request}': {ErrorMessage(text) ?? response.StatusCode.ToString()}", (int)response.StatusCode);
        }
        if (TileServiceError(text) is { } error)
        {
            throw new GViewServerException($"gView Server: {error} ('{request}')", 400);
        }
        return text;
    }

    #endregion

    #region Helper

    async private Task<string> GetStringAsync(string path, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(() => new HttpRequestMessage(HttpMethod.Get, $"{_server}/{path}"), cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new GViewServerException($"gView Server: {ErrorMessage(text) ?? response.StatusCode.ToString()} ({path})", (int)response.StatusCode);
        }
        return text;
    }

    /// <summary>With the token; a 401 gets one new token and one retry</summary>
    async private Task<HttpResponseMessage> SendAsync(Func<HttpRequestMessage> createRequest, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var request = createRequest();
            var token = await GetTokenAsync(renew: attempt > 0, cancellationToken);
            if (token is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            var response = await SendRawAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized && token is not null && attempt == 0)
            {
                response.Dispose();
                request.Dispose();
                continue;
            }
            return response;
        }
    }

    async private Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        try
        {
            return await _httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new GViewServerException($"gView Server didn't answer within {Timeout.TotalSeconds:0} seconds ({request.RequestUri?.AbsolutePath})", 504);
        }
        catch (HttpRequestException ex)
        {
            throw new GViewServerException($"gView Server at {_server} can't be reached: {ex.Message}", 502);
        }
    }

    /// <summary>The message of an error response of the GeoJSON service (<c>errorMessage</c>), or the text</summary>
    static internal string? ErrorMessage(string? body)
    {
        if (String.IsNullOrWhiteSpace(body))
        {
            return null;
        }
        try
        {
            if (JsonNode.Parse(body) is JsonObject json)
            {
                return (json["errorMessage"] ?? json["ErrorMessage"] ?? json["error"] ?? json["message"])?.ToString() ?? body;
            }
        }
        catch (JsonException) { }
        return TileServiceError(body) ?? (body.Length > 300 ? body[..300] : body);
    }

    /// <summary>The tile service answers errors with 200 and an XML element</summary>
    static internal string? TileServiceError(string? text)
    {
        if (String.IsNullOrEmpty(text))
        {
            return null;
        }
        foreach (var element in new[] { "Exception", "ERROR", "FATALERROR" })
        {
            var start = $"<{element}>";
            if (text.TrimStart().StartsWith(start, StringComparison.Ordinal))
            {
                var inner = text.Trim()[start.Length..];
                var end = inner.IndexOf($"</{element}>", StringComparison.Ordinal);
                return WebUtility.HtmlDecode(end >= 0 ? inner[..end] : inner);
            }
        }
        return null;
    }

    #endregion
}

/// <summary>An error of gView Server, with the HTTP status (or 502/504 when it can't be reached)</summary>
public class GViewServerException(string message, int statusCode) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

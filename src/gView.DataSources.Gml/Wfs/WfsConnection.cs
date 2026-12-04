using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Xml;

namespace gView.DataSources.Gml.Wfs;

/// <summary>The WFS versions the client speaks.</summary>
public enum WfsClientVersion
{
    V100,
    V110,
    V200
}

/// <summary>
/// The connection string of a WFS: <c>url=https://…;version=auto;user=…;password=…;header=X-Api-Key: …;pagesize=1000</c>,
/// or just the URL. <c>version</c> is auto (2.0.0, else what the server offers), 2.0.0, 1.1.0 or 1.0.0.
/// </summary>
public sealed class WfsConnection
{
    private static readonly HttpClient _http = new(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromMinutes(10)
    };

    public WfsConnection(string? connectionString)
    {
        var text = (connectionString ?? "").Trim();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (text.Contains("url=", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var index = part.IndexOf('=');
                if (index > 0)
                {
                    options[part[..index].Trim()] = part[(index + 1)..].Trim();
                }
            }
        }
        else
        {
            options["url"] = text;
        }

        Url = options.GetValueOrDefault("url") ?? "";
        Version = options.GetValueOrDefault("version") is { Length: > 0 } version && !version.Equals("auto", StringComparison.OrdinalIgnoreCase) ? version : null;
        User = options.GetValueOrDefault("user") ?? options.GetValueOrDefault("usr");
        Password = options.GetValueOrDefault("password") ?? options.GetValueOrDefault("pwd");
        Header = options.GetValueOrDefault("header");
        PageSize = int.TryParse(options.GetValueOrDefault("pagesize"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var size) && size > 0 ? size : null;
    }

    public string Url { get; }

    /// <summary>The version asked for, null for auto.</summary>
    public string? Version { get; }

    public string? User { get; }

    public string? Password { get; }

    /// <summary>A header sent with every request, e.g. <c>X-Api-Key: secret</c>.</summary>
    public string? Header { get; }

    public int? PageSize { get; }

    /// <summary>An URL with parameters added to <paramref name="baseUrl"/>; values are escaped, empty ones left out.</summary>
    public static string Append(string baseUrl, params (string Name, string? Value)[] parameters)
    {
        var url = new StringBuilder(baseUrl);
        var separator = baseUrl.Contains('?') ? (baseUrl.EndsWith('?') || baseUrl.EndsWith('&') ? "" : "&") : "?";
        foreach (var (name, value) in parameters.Where(p => !string.IsNullOrEmpty(p.Value)))
        {
            url.Append(separator).Append(name).Append('=').Append(Uri.EscapeDataString(value!));
            separator = "&";
        }
        return url.ToString();
    }

    /// <summary>The answer of a GET request as a stream; a status that isn't success throws with the text of the answer.</summary>
    public async Task<Stream> GetAsync(string url, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(User))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes($"{User}:{Password}")));
        }
        if (Header?.IndexOf(':') is int colon and > 0)
        {
            request.Headers.TryAddWithoutValidation(Header[..colon].Trim(), Header[(colon + 1)..].Trim());
        }

        var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            response.Dispose();
            throw new HttpRequestException($"The WFS answered {(int)response.StatusCode} {response.ReasonPhrase}: {Shorten(text)}");
        }
        return new ResponseStream(response, await response.Content.ReadAsStreamAsync(cancellationToken));
    }

    /// <summary>The answer of a GET request as an XML document; an exception report throws.</summary>
    public async Task<XmlDocument> GetXmlAsync(string url, CancellationToken cancellationToken = default)
    {
        await using var stream = await GetAsync(url, cancellationToken);
        using var reader = XmlReader.Create(stream, GmlFeatureStream.ReaderSettings);
        var document = new XmlDocument();
        document.Load(reader);
        if (document.DocumentElement?.LocalName is "ExceptionReport" or "ServiceExceptionReport")
        {
            throw new GmlServiceException(document.DocumentElement.InnerText.Trim());
        }
        return document;
    }

    static private string Shorten(string text)
    {
        text = text.Trim();
        return text.Length > 500 ? text[..500] + "…" : text;
    }

    /// <summary>The stream of an answer that disposes the answer with it.</summary>
    private sealed class ResponseStream(HttpResponseMessage response, Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}

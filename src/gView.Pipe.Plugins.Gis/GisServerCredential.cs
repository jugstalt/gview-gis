using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Credentials;
using gView.Pipe.Abstraction.Nodes;
using System.ComponentModel.DataAnnotations;

namespace gView.Pipe.Plugins.Gis;

/// <summary>
/// A gView Server, reached over HTTP with a client id and secret (ADR 0013): Render Map asks it for maps, Seed Tile
/// Cache renders and drops the tiles of its caches. Pipe never renders a map itself.
/// </summary>
[PipeCredentialType(TypeId, "gView Server",
    Description = "A gView Server for Render Map and Seed Tile Cache, with a client id and secret of the server")]
public sealed class GisServerCredential
{
    public const string TypeId = "6c2e9a47-1d8b-4f35-a0c9-7e4b2d61f8a3";

    [Required, PipeParameter(Label = "URL", Order = 1, Placeholder = "https://maps.example.com/gview-server",
        Description = "The address of gView Server, without a path to a service, e.g. https://maps.example.com/gview-server")]
    public string Url { get; set; } = "";

    [PipeParameter(Label = "Client id", Order = 2,
        Description = "A client (user) of gView Server; empty for services without access rules")]
    public string? ClientId { get; set; }

    [Secret, PipeParameter(Label = "Client secret", Order = 3,
        Description = "The secret of the client, or a reference like secret:env/GVIEW_SERVER_SECRET")]
    public string? ClientSecret { get; set; }

    [PipeParameter(Label = "Timeout (s)", Order = 4,
        Description = "Seconds a request may take; rendering a bundle of a compact tile cache takes long. Default: 300")]
    [Range(5, 86400)]
    public int TimeoutSeconds { get; set; } = 300;

    public string CheckedUrl()
    {
        var url = (Url ?? "").Trim().TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new PipeException($"The gView Server credential has no valid URL: '{Url}'");
        }
        return url;
    }
}

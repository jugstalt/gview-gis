using gView.Framework.Core.Geometry;
using System.Globalization;

namespace gView.DataSources.Files;

/// <summary>
/// The connection string of a file dataset: a path to a file or a folder, or <c>path=…;srs=31256</c> for options.
/// <c>srs</c> is the EPSG code of files that carry none (DXF).
/// </summary>
public sealed class FileConnection
{
    private readonly Dictionary<string, string> _options = new(StringComparer.OrdinalIgnoreCase);

    public FileConnection(string? connectionString)
    {
        var text = (connectionString ?? "").Trim();
        if (text.Contains("path=", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var index = part.IndexOf('=');
                if (index > 0)
                {
                    _options[part[..index].Trim()] = part[(index + 1)..].Trim();
                }
            }
            Path = _options.GetValueOrDefault("path") ?? "";
        }
        else
        {
            Path = text;
        }
    }

    /// <summary>The file or folder.</summary>
    public string Path { get; }

    /// <summary>An option of the connection string, null if it isn't there.</summary>
    public string? this[string name] => _options.GetValueOrDefault(name);

    /// <summary>The EPSG code of option <c>srs</c> (<c>31256</c> or <c>EPSG:31256</c>), null without one.</summary>
    public int? Srs
    {
        get
        {
            var text = this["srs"]?.Trim() ?? "";
            if (text.StartsWith("epsg:", StringComparison.OrdinalIgnoreCase))
            {
                text = text[5..];
            }
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) && code > 0 ? code : null;
        }
    }

    /// <summary>The srs of option <c>srs</c>, null without one.</summary>
    public ISpatialReference? SpatialReference => Srs is { } code ? FileSpatialReferences.FromEpsg(code) : null;

    /// <summary>A connection string of a path with the options of this one, e.g. for one file of a folder.</summary>
    public FileConnection WithPath(string path)
    {
        var options = _options.Where(o => !o.Key.Equals("path", StringComparison.OrdinalIgnoreCase)).Select(o => $"{o.Key}={o.Value}");
        return new FileConnection(string.Join(";", new[] { $"path={path}" }.Concat(options)));
    }
}

/// <summary>Spatial references by EPSG code and by the srsName of OGC documents.</summary>
public static class FileSpatialReferences
{
    public static ISpatialReference? FromEpsg(int code) => gView.Framework.Geometry.SpatialReference.FromID($"epsg:{code}");

    /// <summary>The EPSG code of a spatial reference, null if it has none.</summary>
    public static int? Epsg(ISpatialReference? spatialReference)
    {
        if (spatialReference is null)
        {
            return null;
        }
        if (spatialReference.EpsgCode > 0)
        {
            return spatialReference.EpsgCode;
        }
        var name = spatialReference.Name ?? "";
        return name.StartsWith("epsg:", StringComparison.OrdinalIgnoreCase)
               && int.TryParse(name[5..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) ? code : null;
    }
}

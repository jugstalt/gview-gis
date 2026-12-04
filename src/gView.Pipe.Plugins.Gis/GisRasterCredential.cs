using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Credentials;
using gView.Pipe.Abstraction.Nodes;
using System.ComponentModel.DataAnnotations;

namespace gView.Pipe.Plugins.Gis;

/// <summary>
/// A raster for Raster Value (ADR 0015): one file, a folder of tiles read as one raster, or the URL of a Cloud
/// Optimized GeoTIFF. Read with RasterNet, as gView reads it.
/// </summary>
[PipeCredentialType(TypeId, "Raster",
    Description = "A raster for Raster Value: a file, a folder of tiles (e.g. a DEM in 1 km tiles) or the URL of a Cloud Optimized GeoTIFF")]
public sealed class GisRasterCredential
{
    public const string TypeId = "b4e7d1a2-6c39-4f80-9e5b-38a2f0c71d64";

    [Required, PipeParameter(Label = "Path", Order = 1, Placeholder = @"D:\data\dem",
        Description = @"A raster file (e.g. D:\data\dem.tif), a folder of tiles (e.g. D:\data\dem) or the URL of a Cloud Optimized GeoTIFF")]
    public string Path { get; set; } = "";

    [PipeParameter(Label = "Pattern", Order = 2, Placeholder = "*.tif",
        Description = "For a folder: the files that are tiles, subfolders included, e.g. *.tif or *.asc. Default: *.tif")]
    public string? Pattern { get; set; }

    [PipeParameter(Label = "Srs", Order = 3,
        Description = "EPSG code of a raster that doesn't say its own (no GeoTIFF keys, no .prj), e.g. 31256; empty: as the file says")]
    public int? Srs { get; set; }

    [PipeParameter(Label = "Band", Order = 4,
        Description = "The band to read, from 1, e.g. 1 for a DEM or 2 for the green channel of an image. Default: 1")]
    [Range(1, 1000)]
    public int Band { get; set; } = 1;

    [PipeParameter(Label = "No data", Order = 5,
        Description = "The value of cells without data when the file doesn't declare it or declares a wrong one, e.g. -9999; empty: as the file says")]
    public double? NoData { get; set; }

    public string CheckedPath()
    {
        var path = (Path ?? "").Trim();
        if (path.Length == 0)
        {
            throw new PipeException("The Raster credential has no path");
        }
        return path;
    }
}

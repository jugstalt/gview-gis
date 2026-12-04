using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.Geometry;
using gView.Pipe.Abstraction;
using System.Globalization;
using System.Text.Json.Nodes;

namespace gView.Pipe.Plugins.Gis;

static internal class GisSpatialReferences
{
    static public ISpatialReference FromEpsg(int epsg)
        => SpatialReference.FromID($"epsg:{epsg}")
           ?? throw new PipeException($"gView doesn't know the coordinate system EPSG:{epsg}");

    /// <summary>An EPSG code from a parameter or item field: 31256, "31256" or "EPSG:31256"; null or 0 is none.</summary>
    static public int? ToEpsg(JsonNode? value)
    {
        var text = value?.ToString().Trim() ?? "";
        if (text.StartsWith("epsg:", StringComparison.OrdinalIgnoreCase))
        {
            text = text[5..];
        }
        if (text.Length == 0)
        {
            return null;
        }

        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)
            ? code > 0 ? code : null
            : throw new PipeException($"'{value}' is not an EPSG code");
    }

    /// <summary>The EPSG code of a feature class, or null when gView doesn't know it.</summary>
    static public int? Epsg(IFeatureClass featureClass) => Epsg(featureClass.SpatialReference);

    static public int? Epsg(ISpatialReference? spatialReference)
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
               && int.TryParse(name[5..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var code)
            ? code
            : null;
    }

    /// <summary>Projects a geometry from one EPSG code to another; unchanged when they are equal or one is unknown.</summary>
    static public IGeometry Project(IGeometry geometry, int? from, int? to)
    {
        if (from is not > 0 || to is not > 0 || from == to)
        {
            return geometry;
        }

        return GeometricTransformerFactory.Transform2D(geometry, FromEpsg(from.Value), FromEpsg(to.Value), null)
            ?? throw new PipeException($"Can't project a geometry from EPSG:{from} to EPSG:{to}");
    }

    /// <summary>
    /// Projects a geometry of the spatial nodes through gView, the same way Read Features does. A datum grid shift
    /// (a <c>.gsb</c> file gView finds) replaces the datum of the source or the target srs; null keeps that of gView.
    /// </summary>
    static public SpatialNET.IGeometry2D? Project2D(SpatialNET.IGeometry2D geometry, int from, int to, string? fromGrid = null, string? toGrid = null)
    {
        if (from == to && string.IsNullOrWhiteSpace(fromGrid) && string.IsNullOrWhiteSpace(toGrid))
        {
            return geometry;
        }

        var wkb = FeatureSets.GisFeature.ToWkb(geometry);
        if (wkb is null)
        {
            return null;
        }
        var projected = GeometricTransformerFactory.Transform2D(gView.Framework.OGC.OGC.WKBToGeometry(wkb),
                            WithGrid(FromEpsg(from), fromGrid), WithGrid(FromEpsg(to), toGrid), null)
                        ?? throw new PipeException($"Can't project a geometry from EPSG:{from} to EPSG:{to}");
        return FeatureSets.GisFeature.ToWkb(projected) is { } result
            ? SpatialNET.IO.Wkb.Read(result, GisSpatial.Factory)
            : null;
    }

    /// <summary>The datum grid shifts gView finds, e.g. <c>AT_GIS_GRID.gsb</c>.</summary>
    static public IReadOnlyList<string> GridShifts()
    {
        try
        {
            return GeometricTransformerFactory.SupportedGridShifts().Select(g => g.shortName).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotImplementedException)
        {
            return [];
        }
    }

    static private ISpatialReference WithGrid(ISpatialReference spatialReference, string? grid)
    {
        if (string.IsNullOrWhiteSpace(grid))
        {
            return spatialReference;
        }
        grid = grid.Trim();
        if (!GridShifts().Contains(grid, StringComparer.OrdinalIgnoreCase))
        {
            throw new PipeException($"gView doesn't find the datum grid '{grid}'; put the .gsb file into {GeometricTransformerFactory.PROJ_LIB}");
        }
        if (spatialReference is not SpatialReference known)
        {
            throw new PipeException($"A datum grid can't be set for {spatialReference.Name}");
        }
        // a copy: FromID may hand out the same instance again
        return new SpatialReference(known) { Datum = new GeodeticDatum(grid, grid) };
    }
}

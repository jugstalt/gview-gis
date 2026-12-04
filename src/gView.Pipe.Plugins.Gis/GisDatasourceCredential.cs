using gView.Pipe.Abstraction.Credentials;
using gView.Pipe.Abstraction.Nodes;
using System.ComponentModel.DataAnnotations;

namespace gView.Pipe.Plugins.Gis;

public enum GisDatasourceType
{
    [PipeEnumValue("PostgreSQL with PostGIS, e.g. server=db;port=5432;database=gis;user id=pipe;password=…", Label = "PostGIS")]
    PostGis,

    [PipeEnumValue("SQL Server geometry columns, e.g. Server=db;Database=gis;Trusted_Connection=True", Label = "SQL Server (geometry)")]
    SqlServerGeometry,

    [PipeEnumValue("An Esri SDE geodatabase on SQL Server", Label = "SDE (SQL Server)")]
    SdeSqlServer,

    [PipeEnumValue("A folder of shape files, e.g. D:\\data\\shapes; read and insert only, gView can't update or delete in shape files", Label = "Shape files")]
    ShapeFiles,

    [PipeEnumValue("A GeoPackage file, e.g. D:\\data\\gis.gpkg", Label = "GeoPackage")]
    GeoPackage,

    [PipeEnumValue("A gView feature database on PostgreSQL", Label = "gView FDB (PostgreSQL)")]
    FdbPostgreSql,

    [PipeEnumValue("A gView feature database on SQL Server", Label = "gView FDB (SQL Server)")]
    FdbSqlServer,

    [PipeEnumValue("A gView feature database in a SQLite file", Label = "gView FDB (SQLite)")]
    FdbSqlite,

    [PipeEnumValue("Any other gView dataset plugin, by its plugin GUID", Label = "Other (plugin GUID)")]
    Other,

    [PipeEnumValue("A GeoJSON file or URL, e.g. D:\\data\\stops.geojson or https://example.com/stops.geojson; read only, always EPSG:4326", Label = "GeoJSON")]
    GeoJson,

    [PipeEnumValue("A GML file (2.1 to 3.2), e.g. D:\\data\\parcels.gml, or a folder of them; a schema (.xsd) next to it gives the field types, else the values do", Label = "GML")]
    Gml,

    [PipeEnumValue("A WFS 2.0, 1.1 or 1.0, e.g. https://example.com/wfs or url=https://example.com/wfs;user=pipe;password=…; read only", Label = "WFS")]
    Wfs,

    [PipeEnumValue("A KML or KMZ file, e.g. D:\\data\\stops.kmz, or a folder of them; feature classes points, lines and polygons, always EPSG:4326", Label = "KML")]
    Kml,

    [PipeEnumValue("A DXF drawing (ASCII), e.g. path=D:\\data\\plan.dxf;srs=31256, or a folder of them; a DXF has no srs, srs= gives it", Label = "DXF")]
    Dxf
}

[PipeCredentialType(TypeId, "gView Datasource",
    Description = "A data source of gView GIS (PostGIS, SDE, shape files, GeoPackage, GeoJSON, GML, WFS, KML, DXF, …) for Read Features and Write Features")]
public sealed class GisDatasourceCredential
{
    public const string TypeId = "4f3b8e52-9c1d-4a7e-b6f0-2d5a9e8c1b37";

    [PipeParameter(Label = "Type", Order = 1, Description = "Kind of data source, e.g. PostGIS")]
    public GisDatasourceType Type { get; set; } = GisDatasourceType.PostGis;

    [PipeParameter(Label = "Plugin GUID", Order = 2, ShowWhen = nameof(Type), ShowWhenValues = ["other"],
        Description = "GUID of the gView dataset plugin, e.g. 7a972c29-4955-4899-b142-98f6e05bb063 for OGR")]
    public string? PluginGuid { get; set; }

    [Required, Secret, PipeParameter(Label = "Connection string", Order = 3, Multiline = true,
        Description = "The connection string as gView expects it for this type, e.g. a folder for shape files; may hold a password")]
    public string ConnectionString { get; set; } = "";

    [PipeParameter(Label = "Allow schema changes", Order = 4,
        Description = "Lets the Feature Class node create, replace, truncate and delete feature classes here; off for production data, e.g. on for a test database")]
    public bool AllowSchemaChanges { get; set; }

    static private readonly Dictionary<GisDatasourceType, Guid> PluginGuids = new()
    {
        [GisDatasourceType.PostGis] = new("206CF40B-D4D9-4e85-B872-D2E63C3556BA"),
        [GisDatasourceType.SqlServerGeometry] = new("69A965B6-E7F6-4C67-A8F4-57AEDF9541C3"),
        [GisDatasourceType.SdeSqlServer] = new("F7394B37-1397-4914-B1D0-5A03B11D2949"),
        [GisDatasourceType.ShapeFiles] = new("80F48262-D412-41fb-BF43-2D611A2ABF42"),
        [GisDatasourceType.GeoPackage] = new("35c6d28f-7c69-4639-b8c9-26e64762da00"),
        [GisDatasourceType.FdbPostgreSql] = new("33254063-133D-4b17-AAE2-46AF7A7DA733"),
        [GisDatasourceType.FdbSqlServer] = new("3B870AB5-8BE0-4a00-911D-ECC6C83DD6B4"),
        [GisDatasourceType.FdbSqlite] = new("36DEB6AC-EA0C-4B37-91F1-B2E397351555"),
        [GisDatasourceType.GeoJson] = new("CD6E9CE5-6D67-49C4-8638-393503903011"),
        // the GML dataset, not its database: only the dataset opens a single file
        [GisDatasourceType.Gml] = new("DBABE7F1-FE46-4731-AB2B-8A324C60554E"),
        // the WFS client, KML and DXF datasets of ADR 0012 (gView GIS)
        [GisDatasourceType.Wfs] = new("5E8A3C9D-7B21-4F64-9D3A-1C2B8E6F4A57"),
        [GisDatasourceType.Kml] = new("A3F1C6E2-5B7D-4E19-8C2A-7D4B9E1F3A60"),
        [GisDatasourceType.Dxf] = new("C29D7A41-8E3B-4D52-B6F0-9A1E5C3D7B82")
    };

    /// <summary>
    /// The connection string as the dataset plugin wants it: GeoJSON takes <c>target=…;name=…</c>, the others the text as it is.
    /// </summary>
    public string DatasetConnectionString()
    {
        var text = ConnectionString.Trim();
        if (Type != GisDatasourceType.GeoJson || text.Contains("target=", StringComparison.OrdinalIgnoreCase))
        {
            return text;
        }
        var name = System.IO.Path.GetFileNameWithoutExtension(text.Split('?')[0].TrimEnd('/', '\\'));
        return $"target={text};name={(string.IsNullOrEmpty(name) ? "geojson" : name)}";
    }

    /// <summary>The gView plugin GUID of the dataset type.</summary>
    public Guid DatasetPluginGuid()
    {
        if (Type != GisDatasourceType.Other)
        {
            return PluginGuids[Type];
        }

        return Guid.TryParse(PluginGuid, out var guid)
            ? guid
            : throw new Abstraction.PipeException("The credential has no valid plugin GUID");
    }
}

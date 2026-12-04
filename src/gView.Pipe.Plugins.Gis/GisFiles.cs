using gView.Framework.Core.Data;
using gView.Pipe.Abstraction;
using gView.Pipe.Abstraction.Data;
using gView.Pipe.Abstraction.Nodes;
using System.IO.Compression;

namespace gView.Pipe.Plugins.Gis;

public enum GisSource
{
    [PipeEnumValue("A gView Datasource credential, e.g. PostGIS or a folder of shape files on the server")]
    Credential,

    [PipeEnumValue("A file attached to the input item, e.g. a zipped shape file from a mail or a GeoPackage from SFTP")]
    File
}

public enum GisTarget
{
    [PipeEnumValue("A gView Datasource credential, e.g. PostGIS or a GeoPackage on the server")]
    Credential,

    [PipeEnumValue("A new file, attached to the output item, e.g. a GeoPackage to mail or upload")]
    File
}

public enum GisFileFormat
{
    [PipeEnumValue("From the extension of the file name: .gpkg, .fdb, .zip with shape files, .geojson/.json, .gml/.xml, .kml/.kmz, .dxf")]
    Auto,

    [PipeEnumValue("A GeoPackage, e.g. parcels.gpkg", Label = "GeoPackage")]
    GeoPackage,

    [PipeEnumValue("A gView feature database in a SQLite file, e.g. grid.fdb", Label = "gView FDB (SQLite)")]
    Fdb,

    [PipeEnumValue("Shape files in a ZIP (.shp, .shx, .dbf), e.g. lines.zip", Label = "Shape files (ZIP)")]
    Shape,

    [PipeEnumValue("A GeoJSON file in EPSG:4326, e.g. stops.geojson; read only", Label = "GeoJSON")]
    GeoJson,

    [PipeEnumValue("A GML file, e.g. parcels.gml; written as GML 3.2 with its schema in a ZIP", Label = "GML")]
    Gml,

    [PipeEnumValue("A KML or KMZ file in EPSG:4326, e.g. stops.kmz; written as KMZ when the file name ends in .kmz", Label = "KML")]
    Kml,

    [PipeEnumValue("A DXF drawing, e.g. plan.dxf; it has no srs, so set File srs to read it; written as DXF R2000", Label = "DXF")]
    Dxf
}

/// <summary>
/// Files as data sources of Read, Write and Copy (ADR 0010): an attachment is written into a temp folder and opened
/// there as a gView dataset through a credential that points to it; a new file is made there and attached afterwards.
/// </summary>
static internal class GisFiles
{
    public const string DefaultAttachment = "data";

    /// <summary>Unpacked ZIPs: more is refused, against archives made to fill the disk.</summary>
    public const long MaxUnpackedBytes = 4L * 1024 * 1024 * 1024;
    public const int MaxEntries = 10_000;

    static public string AttachmentName(string? attachment) => string.IsNullOrWhiteSpace(attachment) ? DefaultAttachment : attachment.Trim();

    /// <summary>The file attached to <paramref name="item"/>, written into the temp folder and opened as a data source.</summary>
    /// <param name="fileSrs">The EPSG code of a file without one, e.g. a DXF; null: as the file says</param>
    static public async Task<GisDatasourceCredential> OpenAsync(IPipeNodeContext context, PipeItem item, string? attachment, GisFileFormat format,
        GisTempFolder temp, CancellationToken cancellationToken, int? fileSrs = null)
    {
        var name = AttachmentName(attachment);
        if (!item.Binary.TryGetValue(name, out var reference))
        {
            throw new PipeException($"The item has no attachment '{name}'"
                                    + (item.Binary.Count > 0 ? $"; it has {string.Join(", ", item.Binary.Keys)}" : "; read a file first, e.g. with Read File or HTTP Request"));
        }

        var folder = temp.NewFolder();
        var path = Path.Combine(folder, SafeFileName(reference.FileName, "data"));
        await using (var source = await context.BinaryStore.OpenReadAsync(reference, cancellationToken))
        await using (var file = File.Create(path))
        {
            await source.CopyToAsync(file, cancellationToken);
        }
        return await LocateAsync(path, format, fileSrs);
    }

    /// <summary>A credential for a file on disk: a ZIP is unpacked next to it first.</summary>
    static internal async Task<GisDatasourceCredential> LocateAsync(string path, GisFileFormat format, int? fileSrs = null)
    {
        if (Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            var unpacked = Path.Combine(Path.GetDirectoryName(path)!, "unzipped");
            Unzip(path, unpacked);
            return await LocateAsync(FindInArchive(unpacked, format, Path.GetFileName(path)), format, fileSrs);
        }

        // GML and DXF take the srs of files without one (ADR 0012)
        string FileConnection() => fileSrs is { } srs ? $"path={path};srs={srs}" : path;

        var resolved = format == GisFileFormat.Auto ? FormatOf(path) : format;
        return resolved switch
        {
            GisFileFormat.GeoPackage => new GisDatasourceCredential { Type = GisDatasourceType.GeoPackage, ConnectionString = path },
            GisFileFormat.Fdb => new GisDatasourceCredential { Type = GisDatasourceType.FdbSqlite, ConnectionString = await FdbConnectionStringAsync(path) },
            GisFileFormat.Shape => new GisDatasourceCredential
            {
                Type = GisDatasourceType.ShapeFiles,
                ConnectionString = Directory.Exists(path) ? path : Path.GetDirectoryName(path)!
            },
            GisFileFormat.GeoJson => new GisDatasourceCredential { Type = GisDatasourceType.GeoJson, ConnectionString = path },
            // a schema next to it gives the field types, else the values do
            GisFileFormat.Gml => new GisDatasourceCredential { Type = GisDatasourceType.Gml, ConnectionString = FileConnection() },
            GisFileFormat.Kml => new GisDatasourceCredential { Type = GisDatasourceType.Kml, ConnectionString = path },
            GisFileFormat.Dxf => new GisDatasourceCredential { Type = GisDatasourceType.Dxf, ConnectionString = FileConnection() },
            _ => throw new PipeException($"'{Path.GetFileName(path)}' has no format gView reads; set Format, or use .gpkg, .fdb, .zip with shape files, .geojson, .gml, .kml, .kmz or .dxf")
        };
    }

    static public GisFileFormat FormatOf(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".gpkg" => GisFileFormat.GeoPackage,
        ".fdb" => GisFileFormat.Fdb,
        ".shp" => GisFileFormat.Shape,
        ".zip" => GisFileFormat.Shape,
        ".geojson" or ".json" => GisFileFormat.GeoJson,
        ".gml" or ".xml" => GisFileFormat.Gml,
        ".kml" or ".kmz" => GisFileFormat.Kml,
        ".dxf" => GisFileFormat.Dxf,
        _ => GisFileFormat.Auto
    };

    // a shape folder, or the one file of a known format in the archive
    static private string FindInArchive(string folder, GisFileFormat format, string archive)
    {
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => !f.Contains("__MACOSX", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).StartsWith("._", StringComparison.Ordinal))
            .ToList();

        var shapes = files.Where(f => Path.GetExtension(f).Equals(".shp", StringComparison.OrdinalIgnoreCase)).ToList();
        if (format is GisFileFormat.Auto or GisFileFormat.Shape && shapes.Count > 0)
        {
            var folders = shapes.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (folders.Count > 1)
            {
                throw new PipeException($"The shape files of '{archive}' lie in {folders.Count} folders; put them into one");
            }
            return shapes[0];
        }

        var known = files.Where(f => format == GisFileFormat.Auto
                ? FormatOf(f) is not (GisFileFormat.Auto or GisFileFormat.Shape)
                : FormatOf(f) == format)
            .ToList();
        return known.Count switch
        {
            1 => known[0],
            0 => throw new PipeException($"'{archive}' holds no shape files and no .gpkg, .fdb, .geojson, .gml, .kml, .kmz or .dxf; it has "
                                         + (files.Count == 0 ? "nothing" : string.Join(", ", files.Take(10).Select(Path.GetFileName)))),
            _ => throw new PipeException($"'{archive}' holds {known.Count} files to read ({string.Join(", ", known.Take(10).Select(Path.GetFileName))}); one per archive")
        };
    }

    /// <summary>Unpacks only into <paramref name="target"/>, within <see cref="MaxEntries"/> and <see cref="MaxUnpackedBytes"/>.</summary>
    static internal void Unzip(string zip, string target)
    {
        Directory.CreateDirectory(target);
        var root = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        long total = 0;
        try
        {
            using var archive = ZipFile.OpenRead(zip);
            if (archive.Entries.Count > MaxEntries)
            {
                throw new PipeException($"'{Path.GetFileName(zip)}' has {archive.Entries.Count:N0} entries; at most {MaxEntries:N0} are unpacked");
            }
            foreach (var entry in archive.Entries)
            {
                var destination = Path.GetFullPath(Path.Combine(target, entry.FullName));
                if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(entry.FullName))
                {
                    throw new PipeException($"'{Path.GetFileName(zip)}' has an entry outside the archive: {entry.FullName}");
                }
                if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                using var input = entry.Open();
                using var output = File.Create(destination);
                var buffer = new byte[81920];
                int read;
                // the sizes in the archive may lie: count what really comes out
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > MaxUnpackedBytes)
                    {
                        throw new PipeException($"'{Path.GetFileName(zip)}' unpacks to more than {MaxUnpackedBytes / (1024 * 1024 * 1024)} GB");
                    }
                    output.Write(buffer, 0, read);
                }
            }
        }
        catch (InvalidDataException ex)
        {
            throw new PipeException($"'{Path.GetFileName(zip)}' is no ZIP archive: {ex.Message}");
        }
    }

    // a SQLite FDB holds datasets; the first one is read
    static private async Task<string> FdbConnectionStringAsync(string path)
    {
        var database = new gView.DataSources.Fdb.SQLite.SQLiteFDB();
        try
        {
            if (!await database.Open(path))
            {
                throw new PipeException($"Can't open '{Path.GetFileName(path)}' as a gView FDB: {database.LastErrorMessage}");
            }
            var names = await database.DatasetNames() ?? [];
            if (names.Length == 0)
            {
                throw new PipeException($"'{Path.GetFileName(path)}' has no dataset");
            }
            return $"Data Source={path};dsname={names[0]}";
        }
        finally
        {
            database.Dispose();
        }
    }

    #region new files

    /// <summary>The format of a new file: Format, else the extension of the file name, else GeoPackage.</summary>
    static public GisFileFormat TargetFormat(GisFileFormat format, string? fileName)
    {
        var resolved = format != GisFileFormat.Auto ? format
            : !string.IsNullOrWhiteSpace(fileName) && FormatOf(fileName) is var fromName && fromName != GisFileFormat.Auto ? fromName
            : GisFileFormat.GeoPackage;
        if (resolved == GisFileFormat.GeoJson)
        {
            throw new PipeException("gView doesn't write GeoJSON files; the items are GeoJSON already: write them with Convert to File (JSON), or choose another format");
        }
        return resolved;
    }

    /// <summary>The file name of a new file: the one given, with the extension of its format, or the feature class with it.</summary>
    static public string TargetFileName(string? fileName, string featureClass, GisFileFormat format)
    {
        var name = SafeFileName(string.IsNullOrWhiteSpace(fileName) ? featureClass : fileName.Trim(), "features");
        var extension = format switch
        {
            GisFileFormat.Fdb => ".fdb",
            // shape files and GML with its schema are several files
            GisFileFormat.Shape or GisFileFormat.Gml => ".zip",
            GisFileFormat.Kml => Path.GetExtension(name).Equals(".kmz", StringComparison.OrdinalIgnoreCase) ? ".kmz" : ".kml",
            GisFileFormat.Dxf => ".dxf",
            _ => ".gpkg"
        };
        return Path.GetExtension(name).Equals(extension, StringComparison.OrdinalIgnoreCase) ? name : Path.GetFileNameWithoutExtension(name) + extension;
    }

    /// <summary>An empty data source of <paramref name="format"/> in the temp folder; schema changes are allowed there.</summary>
    static public async Task<NewFile> CreateAsync(GisTempFolder temp, GisFileFormat format, string fileName, string featureClass)
    {
        var folder = temp.NewFolder();
        var path = Path.Combine(folder, fileName);
        switch (format)
        {
            case GisFileFormat.GeoPackage:
            {
                var database = new gView.DataSources.GeoPackage.GeoPackageDataset();
                if (!database.Create(path))
                {
                    throw new PipeException($"Can't create the GeoPackage '{fileName}': {database.LastErrorMessage}");
                }
                database.Dispose();
                return new NewFile(format, path, fileName, new GisDatasourceCredential { Type = GisDatasourceType.GeoPackage, ConnectionString = path, AllowSchemaChanges = true });
            }
            case GisFileFormat.Fdb:
            {
                var database = new gView.DataSources.Fdb.SQLite.SQLiteFDB();
                try
                {
                    var dsname = SafeFileName(featureClass, "features");
                    if (!database.Create(path) || !await database.Open(path) || await database.CreateDataset(dsname, null!) < 0)
                    {
                        throw new PipeException($"Can't create the gView FDB '{fileName}': {database.LastErrorMessage}");
                    }
                    return new NewFile(format, path, fileName, new GisDatasourceCredential
                    {
                        Type = GisDatasourceType.FdbSqlite, ConnectionString = $"Data Source={path};dsname={dsname}", AllowSchemaChanges = true
                    });
                }
                finally
                {
                    database.Dispose();
                }
            }
            case GisFileFormat.Shape:
            {
                var shapes = Path.Combine(folder, "shapes");
                Directory.CreateDirectory(shapes);
                return new NewFile(format, shapes, fileName, new GisDatasourceCredential { Type = GisDatasourceType.ShapeFiles, ConnectionString = shapes, AllowSchemaChanges = true });
            }
            case GisFileFormat.Gml:
            case GisFileFormat.Kml:
            case GisFileFormat.Dxf:
            {
                // the dataset writes its files into a folder; KML and DXF are one file, GML two (with its schema)
                var files = Path.Combine(folder, format.ToString().ToLowerInvariant());
                Directory.CreateDirectory(files);
                var type = format switch
                {
                    GisFileFormat.Kml => GisDatasourceType.Kml,
                    GisFileFormat.Dxf => GisDatasourceType.Dxf,
                    _ => GisDatasourceType.Gml
                };
                return new NewFile(format, files, fileName, new GisDatasourceCredential { Type = type, ConnectionString = files, AllowSchemaChanges = true });
            }
            default:
                throw new PipeException($"gView doesn't write {format} files");
        }
    }

    /// <summary>A new data source in the temp folder; <see cref="AttachAsync"/> stores it once its dataset is closed.</summary>
    public sealed record NewFile(GisFileFormat Format, string Path, string FileName, GisDatasourceCredential Credential)
    {
        /// <summary>
        /// The file into the binary store of the run: a folder (shape files, GML with its schema) as a ZIP, the one file
        /// of KML and DXF as it is, a KMZ as ZIP with the KML as <c>doc.kml</c>.
        /// </summary>
        public async Task<PipeBinaryRef> AttachAsync(IPipeNodeContext context, CancellationToken cancellationToken)
        {
            var file = Path;
            if (Format is GisFileFormat.Kml or GisFileFormat.Dxf && Directory.Exists(Path))
            {
                var written = Directory.GetFiles(Path, Format == GisFileFormat.Kml ? "*.kml" : "*.dxf");
                if (written.Length != 1)
                {
                    throw new PipeException($"The new {Format} file wasn't written ({written.Length} files)");
                }
                file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, FileName);
                if (System.IO.Path.GetExtension(FileName).Equals(".kmz", StringComparison.OrdinalIgnoreCase))
                {
                    using var archive = ZipFile.Open(file, ZipArchiveMode.Create);
                    archive.CreateEntryFromFile(written[0], "doc.kml", CompressionLevel.Optimal);
                }
                else
                {
                    File.Move(written[0], file);
                }
            }
            else if (Directory.Exists(Path))
            {
                file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Path)!, FileName);
                ZipFile.CreateFromDirectory(Path, file, CompressionLevel.Optimal, includeBaseDirectory: false);
            }
            GisTempFolder.ReleaseFiles();
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return await context.BinaryStore.StoreAsync(stream, FileName, MimeType(FileName), cancellationToken);
        }
    }

    static private string MimeType(string fileName) => System.IO.Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".gpkg" => "application/geopackage+sqlite3",
        ".fdb" => "application/x-sqlite3",
        ".zip" => "application/zip",
        ".gml" => "application/gml+xml",
        ".kml" => "application/vnd.google-earth.kml+xml",
        ".kmz" => "application/vnd.google-earth.kmz",
        ".dxf" => "image/vnd.dxf",
        _ => "application/octet-stream"
    };

    #endregion

    /// <summary>A file name without folders or characters the file system refuses.</summary>
    static public string SafeFileName(string? name, string fallback)
    {
        var file = System.IO.Path.GetFileName((name ?? "").Replace('\\', '/').Split('/').Last()).Trim();
        foreach (var invalid in System.IO.Path.GetInvalidFileNameChars())
        {
            file = file.Replace(invalid, '_');
        }
        return file.Length == 0 || file is "." or ".." ? fallback : file;
    }

    /// <summary>
    /// The feature class of a file: the one named, or, when the name is empty, the only one that has features
    /// (a GeoJSON file has one class per geometry type).
    /// </summary>
    static public async Task<IFeatureClass> FeatureClassAsync(IFeatureDataset dataset, string? name)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            return await GisDatasets.FeatureClassAsync(dataset, name);
        }

        var classes = (await dataset.Elements()).Select(e => e.Class).OfType<IFeatureClass>().ToList();
        if (classes.Count == 0 && Directory.Exists(dataset.ConnectionString))
        {
            // a shape folder lists only the classes it opened by name: its .shp files are the classes
            var names = Directory.GetFiles(dataset.ConnectionString, "*.shp").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order().ToList();
            return names.Count switch
            {
                1 => await GisDatasets.FeatureClassAsync(dataset, names[0]),
                0 => throw new PipeException("The file has no feature class"),
                _ => throw new PipeException($"The file has {names.Count} feature classes; enter one in Feature class: {string.Join(", ", names.Take(20))}")
            };
        }
        if (classes.Count > 1)
        {
            var withFeatures = new List<IFeatureClass>();
            foreach (var featureClass in classes)
            {
                if (await HasFeaturesAsync(featureClass))
                {
                    withFeatures.Add(featureClass);
                }
            }
            if (withFeatures.Count > 0)
            {
                classes = withFeatures;
            }
        }
        return classes.Count switch
        {
            1 => classes[0],
            0 => throw new PipeException("The file has no feature class"),
            _ => throw new PipeException($"The file has {classes.Count} feature classes; enter one in Feature class: {string.Join(", ", classes.Select(c => c.Name).Take(20))}")
        };
    }

    // not every dataset counts (GeoJSON doesn't): the first feature tells
    static private async Task<bool> HasFeaturesAsync(IFeatureClass featureClass)
    {
        using var cursor = await featureClass.GetFeatures(new gView.Framework.Data.Filters.QueryFilter { SubFields = "*" });
        return cursor is not null && await cursor.NextFeature() is not null;
    }
}

/// <summary>
/// The temp folder of a node run, <c>&lt;temp&gt;/gview-pipe-gis/&lt;execution&gt;/&lt;guid&gt;</c> (ADR 0010); deleted when the node ends,
/// and folders older than a day when the plugin starts.
/// </summary>
internal sealed class GisTempFolder : IDisposable
{
    public const string RootName = "gview-pipe-gis";

    static public string Root => Path.Combine(Path.GetTempPath(), RootName);

    private readonly string _execution;
    private int _next;

    public GisTempFolder(string executionId)
    {
        _execution = Path.Combine(Root, GisFiles.SafeFileName(executionId, "run"));
        FullPath = Path.Combine(_execution, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(FullPath);
    }

    public string FullPath { get; }

    /// <summary>A new empty sub folder, one per file.</summary>
    public string NewFolder()
    {
        var folder = Path.Combine(FullPath, (++_next).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        return folder;
    }

    /// <summary>
    /// Closes the SQLite connections the pool keeps open after a GeoPackage or FDB was disposed, so its file can be read
    /// whole and deleted. Only idle connections are closed: other runs keep theirs.
    /// </summary>
    static public void ReleaseFiles()
    {
        try
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    public void Dispose()
    {
        ReleaseFiles();
        if (!TryDelete(FullPath))
        {
            // SQLite may still hold the file a moment after its connection was closed
            GC.Collect();
            GC.WaitForPendingFinalizers();
            TryDelete(FullPath);
        }
        try
        {
            if (Directory.Exists(_execution) && !Directory.EnumerateFileSystemEntries(_execution).Any())
            {
                Directory.Delete(_execution);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Deletes what runs left behind that a stopped service didn't end.</summary>
    static public void CleanUp(TimeSpan olderThan)
    {
        try
        {
            if (!Directory.Exists(Root))
            {
                return;
            }
            foreach (var folder in Directory.EnumerateDirectories(Root))
            {
                if (Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow - olderThan)
                {
                    TryDelete(folder);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static private bool TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

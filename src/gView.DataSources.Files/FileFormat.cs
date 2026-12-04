using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;

namespace gView.DataSources.Files;

/// <summary>
/// A file format of a file dataset: what a scan finds in a file, the features of one class, and a writer for a new file.
/// One instance serves all files of its format; it keeps no state between calls.
/// </summary>
public interface IFileFormat
{
    /// <summary>The extensions of files of the format, lower case with the dot, e.g. <c>.kml</c>.</summary>
    IReadOnlyList<string> Extensions { get; }

    /// <summary>The feature classes of a file, with schema, count and envelope; read once and kept (<see cref="FileScanCache"/>).</summary>
    FileScan Scan(string path, FileConnection connection, CancellationToken cancellationToken = default);

    /// <summary>The features of one class, read from the file as they are needed; fields by name, geometry in the srs of the class.</summary>
    IEnumerable<IFeature> Read(string path, FileClassInfo featureClass, FileConnection connection);

    /// <summary>A writer for a new file of one feature class in <paramref name="folder"/>.</summary>
    IFileClassWriter CreateWriter(string folder, string name, IGeometryDef geometryDef, IFieldCollection fields);

    /// <summary>The srs a new file has: that of the definition, or a fixed one, e.g. EPSG:4326 for KML.</summary>
    ISpatialReference? TargetSpatialReference(IGeometryDef geometryDef) => geometryDef.SpatialReference;

    /// <summary>The files of a feature class written into <paramref name="folder"/> as <paramref name="name"/>, e.g. the .gml and its .xsd.</summary>
    IEnumerable<string> FilesOf(string folder, string name) => Extensions.Take(1).Select(extension => Path.Combine(folder, name + extension));
}

/// <summary>What a scan of a file found: its feature classes and what it skipped, e.g. <c>SPLINE: 3</c>.</summary>
public sealed record FileScan(IReadOnlyList<FileClassInfo> Classes, IReadOnlyDictionary<string, int> Skipped)
{
    /// <summary>The skipped things as one line, empty if none.</summary>
    public string SkippedText => string.Join(", ", Skipped.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => $"{s.Key}: {s.Value:N0}"));
}

/// <summary>A feature class as a scan finds it in a file.</summary>
/// <param name="Name">The name in the file, e.g. <c>points</c> or the feature type of a GML</param>
/// <param name="Key">What the format needs to find the features again, e.g. the qualified type name</param>
public sealed record FileClassInfo(string Name, string Key, GeometryType GeometryType, ISpatialReference? SpatialReference, FieldCollection Fields,
    IEnvelope? Envelope, int Count);

/// <summary>Writes the features of one new feature class into its file.</summary>
public interface IFileClassWriter : IDisposable
{
    /// <summary>The file written, e.g. <c>parcels.gml</c>.</summary>
    string Path { get; }

    void Write(IFeature feature);

    /// <summary>Completes the file; nothing can be written afterwards. Called again, it does nothing.</summary>
    void Close();
}

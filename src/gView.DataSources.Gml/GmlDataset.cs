using gView.DataSources.Files;
using gView.Framework.Core.Common;

namespace gView.DataSources.Gml;

/// <summary>
/// A GML file, or a folder of them (ADR 0012). The plugin GUID is that of the former GML dataset, so maps that use
/// GML still open.
/// </summary>
[RegisterPlugIn("DBABE7F1-FE46-4731-AB2B-8A324C60554E")]
public sealed class GmlDataset : FileFeatureDataset
{
    protected override IFileFormat Format => GmlFileFormat.Instance;

    protected override FileFeatureDatabase CreateDatabase() => new GmlDatabase();

    public override string DatasetGroupName => "OGC/GML Dataset";

    public override string DatasetName => "GML Dataset";

    public override string ProviderName => "gView GML Provider";
}

/// <summary>A folder that new GML files are written into, each with its schema (<c>.xsd</c>).</summary>
[RegisterPlugIn("93474BC6-9E24-45ff-B21D-1D8CF0E9D30A")]
public sealed class GmlDatabase : FileFeatureDatabase
{
    protected override IFileFormat Format => GmlFileFormat.Instance;

    protected override FileFeatureDataset CreateDataset() => new GmlDataset();

    public override string DatabaseName => "OGC GML";
}

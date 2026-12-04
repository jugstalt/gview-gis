using gView.DataSources.Files;
using gView.Framework.Core.Common;

namespace gView.DataSources.Kml;

/// <summary>A KML or KMZ file, or a folder of them (ADR 0012).</summary>
[RegisterPlugIn("A3F1C6E2-5B7D-4E19-8C2A-7D4B9E1F3A60")]
public sealed class KmlDataset : FileFeatureDataset
{
    protected override IFileFormat Format => KmlFileFormat.Instance;

    protected override FileFeatureDatabase CreateDatabase() => new KmlDatabase();

    public override string DatasetGroupName => "KML";

    public override string DatasetName => "KML Dataset";

    public override string ProviderName => "gView KML Provider";
}

/// <summary>A folder that new KML files are written into, in EPSG:4326.</summary>
[RegisterPlugIn("B84E2D17-3C9A-4F65-A1D8-2E6C7F0B9D41")]
public sealed class KmlDatabase : FileFeatureDatabase
{
    protected override IFileFormat Format => KmlFileFormat.Instance;

    protected override FileFeatureDataset CreateDataset() => new KmlDataset();

    public override string DatabaseName => "KML";
}

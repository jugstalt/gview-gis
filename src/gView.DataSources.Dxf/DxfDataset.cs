using gView.DataSources.Files;
using gView.Framework.Core.Common;

namespace gView.DataSources.Dxf;

/// <summary>A DXF file, or a folder of them (ADR 0012). The srs is that of <c>srs=</c> in the connection string.</summary>
[RegisterPlugIn("C29D7A41-8E3B-4D52-B6F0-9A1E5C3D7B82")]
public sealed class DxfDataset : FileFeatureDataset
{
    protected override IFileFormat Format => DxfFileFormat.Instance;

    protected override FileFeatureDatabase CreateDatabase() => new DxfDatabase();

    public override string DatasetGroupName => "DXF";

    public override string DatasetName => "DXF Dataset";

    public override string ProviderName => "gView DXF Provider";
}

/// <summary>A folder that new DXF files (R2000) are written into.</summary>
[RegisterPlugIn("D5E83B60-1F4C-4A97-8D2E-6B0C9A7F4E13")]
public sealed class DxfDatabase : FileFeatureDatabase
{
    protected override IFileFormat Format => DxfFileFormat.Instance;

    protected override FileFeatureDataset CreateDataset() => new DxfDataset();

    public override string DatabaseName => "DXF";
}

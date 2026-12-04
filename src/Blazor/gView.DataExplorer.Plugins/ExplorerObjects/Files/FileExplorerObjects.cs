using gView.DataSources.Dxf;
using gView.DataSources.Files;
using gView.DataSources.Gml;
using gView.DataSources.Kml;
using gView.Framework.Core.Common;
using gView.Framework.DataExplorer.Abstraction;
using System.Collections.Generic;
using System.IO;

namespace gView.DataExplorer.Plugins.ExplorerObjects.Files;

/// <summary>A GML file; the plugin GUID is that of the former GML explorer object.</summary>
[RegisterPlugIn("5767BD6D-1F74-4A60-900C-646463593F92")]
public class GmlExplorerObject : FileDatasetExplorerObject
{
    public GmlExplorerObject() : base() { }

    private GmlExplorerObject(IExplorerObject parent, string filename) : base(parent, filename) { }

    protected override FileDatasetExplorerObject Create(IExplorerObject parent, string filename) => new GmlExplorerObject(parent, filename);

    protected override FileFeatureDataset CreateDataset() => new GmlDataset();

    protected override IEnumerable<string> CompanionFiles(string filename) => [Path.ChangeExtension(filename, ".xsd")];

    public override string Filter => "*.gml";

    public override string Type => "GML File";

    public override string Icon => "basic:code-markup";
}

/// <summary>A KML or KMZ file; the plugin GUID is that of the former KML explorer object of OGR.</summary>
[RegisterPlugIn("6D0126BD-144B-42CA-96BE-ED0C4BCD18D8")]
public class KmlExplorerObject : FileDatasetExplorerObject
{
    public KmlExplorerObject() : base() { }

    private KmlExplorerObject(IExplorerObject parent, string filename) : base(parent, filename) { }

    protected override FileDatasetExplorerObject Create(IExplorerObject parent, string filename) => new KmlExplorerObject(parent, filename);

    protected override FileFeatureDataset CreateDataset() => new KmlDataset();

    public override string Filter => "*.kml|*.kmz";

    public override string Type => "KML File";

    public override string Icon => "basic:globe2";
}

/// <summary>A DXF drawing; the plugin GUID is that of the former DXF explorer object of OGR. It has no srs.</summary>
[RegisterPlugIn("B15E022B-3ECC-45F9-8E36-E02946B12945")]
public class DxfExplorerObject : FileDatasetExplorerObject
{
    public DxfExplorerObject() : base() { }

    private DxfExplorerObject(IExplorerObject parent, string filename) : base(parent, filename) { }

    protected override FileDatasetExplorerObject Create(IExplorerObject parent, string filename) => new DxfExplorerObject(parent, filename);

    protected override FileFeatureDataset CreateDataset() => new DxfDataset();

    public override string Filter => "*.dxf";

    public override string Type => "DXF File";

    public override string Icon => "basic:code-markup";
}

using gView.DataSources.Gml.Wfs;
using gView.Framework.Core.Data;
using gView.Interoperability.OGC.Dataset.WMS;

namespace gView.Interoperability.OGC.Dataset.WFS
{
    /// <summary>A feature type of the WFS part of a WMS dataset: its dataset is the WMS dataset, and it has a WMS style.</summary>
    internal class WFSFeatureClass : WfsFeatureClass, IWMSStyle
    {
        private readonly WMSDataset _parent;

        public WFSFeatureClass(WfsDatasetBase wfs, WMSDataset parent, WfsFeatureType type, WfsSchema schema)
            : base(wfs, type, schema)
        {
            _parent = parent;
        }

        public override IDataset Dataset => _parent;  // the WMS dataset is the parent

        public string Style { get; internal set; }
    }
}

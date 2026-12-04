using gView.DataSources.Gml.Wfs;
using gView.Framework.Core.Data;
using gView.Interoperability.OGC.Dataset.WMS;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace gView.Interoperability.OGC.Dataset.WFS
{
    /// <summary>
    /// The WFS part of a WMS dataset (types WFS and WMS_WFS). It uses the WFS client of gView.DataSources.Gml (ADR 0012);
    /// its classes belong to the WMS dataset and carry the WMS style.
    /// </summary>
    internal class WFSDataset : WfsDatasetBase
    {
        private readonly WMSDataset _parent;
        private List<IDatasetElement> _elements = new List<IDatasetElement>();

        public WFSDataset(WMSDataset parent, string url)
        {
            _parent = parent;
            SetConnectionString(url).GetAwaiter().GetResult();
        }

        new async public Task<bool> Open()
        {
            _elements = new List<IDatasetElement>();
            if (!await base.Open())
            {
                return false;
            }
            _elements = await base.Elements();
            foreach (var element in _elements.OfType<ILayer>())
            {
                element.Title = element.Class.Name;
            }
            return true;
        }

        new public List<IDatasetElement> Elements => _elements;

        public IDatasetElement this[string name]
            => _elements.FirstOrDefault(e => e?.Class?.Name == name)
               ?? _elements.FirstOrDefault(e => e?.Class is WFSFeatureClass c && c.FeatureType.LocalName == name);

        protected override WfsFeatureClass CreateFeatureClass(WfsFeatureType type, WfsSchema schema)
            => new WFSFeatureClass(this, _parent, type, schema);
    }
}

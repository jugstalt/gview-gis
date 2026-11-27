#nullable enable

using gView.Framework.Core.Carto;
using gView.Framework.Core.Data;
using System.Collections.Generic;

namespace gView.Framework.Cartography.Rendering.TileScales
{
    /// <summary>
    /// Feature and label renderer plans of one layer, used to convert/sync many layers
    /// of a map at once.
    /// </summary>
    public class TileScaleLayerPlan
    {
        private TileScaleLayerPlan(IFeatureLayer layer, TileScaleRendererPlan? featurePlan, TileScaleRendererPlan? labelPlan)
        {
            Layer = layer;
            FeaturePlan = featurePlan;
            LabelPlan = labelPlan;
        }

        public IFeatureLayer Layer { get; }

        /// <summary>null: the layer has no feature renderer</summary>
        public TileScaleRendererPlan? FeaturePlan { get; }

        /// <summary>null: the layer has no label renderer</summary>
        public TileScaleRendererPlan? LabelPlan { get; }

        public bool HasChanges(bool features, bool labels)
            => (features && FeaturePlan?.HasChanges == true)
            || (labels && LabelPlan?.HasChanges == true);

        public static TileScaleLayerPlan Create(IFeatureLayer layer, IEnumerable<double> tileScales)
        {
            TileScaleRendererPlan? featurePlan = null, labelPlan = null;

            if (layer.FeatureRenderer is not null)
            {
                var (min, max) = TileScaleVisibility.VisibleRange(layer, labels: false);
                featurePlan = TileScaleRendererPlan.Create(layer.FeatureRenderer, tileScales, min, max);
            }

            if (layer.LabelRenderer is not null)
            {
                var (min, max) = TileScaleVisibility.VisibleRange(layer, labels: true);
                labelPlan = TileScaleRendererPlan.Create(layer.LabelRenderer, tileScales, min, max);
            }

            return new TileScaleLayerPlan(layer, featurePlan, labelPlan);
        }

        /// <summary>
        /// Sets the new renderers on the layer. Returns true, if anything was changed.
        /// </summary>
        public bool Apply(bool features, bool labels)
        {
            bool changed = false;

            if (features && FeaturePlan?.HasChanges == true
                && FeaturePlan.Build() is IFeatureRenderer featureRenderer)
            {
                Layer.FeatureRenderer = featureRenderer;
                changed = true;
            }

            if (labels && LabelPlan?.HasChanges == true
                && LabelPlan.Build() is ILabelRenderer labelRenderer)
            {
                Layer.LabelRenderer = labelRenderer;
                changed = true;
            }

            return changed;
        }
    }
}

#nullable enable

using gView.Framework.Core.Data;

namespace gView.Framework.Core.Carto
{
    /// <summary>
    /// A feature renderer that draws only some features (eg. a Value Map renderer without
    /// "all other values"). Used by label renderers that only label the features the
    /// feature renderer draws. A renderer that does not implement this interface draws
    /// every feature.
    /// </summary>
    public interface IDrawsFeatureRenderer
    {
        /// <summary>
        /// True, if the renderer draws a symbol for the feature at this map scale.
        /// The feature must contain the fields the renderer adds in PrepareQueryFilter.
        /// </summary>
        bool DrawsFeature(IFeature feature, double mapScale);
    }
}

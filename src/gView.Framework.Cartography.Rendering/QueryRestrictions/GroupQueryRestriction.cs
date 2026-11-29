#nullable enable

using gView.Framework.Cartography.Rendering.Abstractions;
using gView.Framework.Core.Carto;
using gView.Framework.Core.Data;
using System.Linq;

namespace gView.Framework.Cartography.Rendering.QueryRestrictions
{
    internal static class GroupQueryRestriction
    {
        /// <summary>
        /// Same rule as the scale renderers draw: a bound &lt;= 1 is open.
        /// An unknown map scale (&lt;= 0) counts every item as active.
        /// </summary>
        public static bool IsActive(this IScaledependent item, double mapScale)
            => mapScale <= 0
            || (!(item.MinimumScale > 1 && item.MinimumScale > mapScale)
                && !(item.MaximumScale > 1 && item.MaximumScale < mapScale));

        /// <summary>
        /// An item active at the map scale draws the feature (renderers that don't implement
        /// <see cref="IDrawsFeatureRenderer"/> draw every feature).
        /// </summary>
        public static bool DrawsFeature(IRendererGroup items, IFeature feature, double mapScale)
            => items
                .Where(i => i?.Renderer is not null)
                .Where(i => i is not IScaledependent scaledependent || scaledependent.IsActive(mapScale))
                .Any(i => i.Renderer is not IDrawsFeatureRenderer drawsFeature || drawsFeature.DrawsFeature(feature, mapScale));

        /// <summary>
        /// OR of the restrictions of the group items (only the ones active at the map scale,
        /// if they are scale dependent). An item that needs all features: <see cref="QueryRestriction.AllFeatures"/>.
        /// No active item: <see cref="QueryRestriction.NoFeatures"/>.
        /// </summary>
        public static QueryRestriction ForGroup(IRendererGroup items, IFeatureLayer layer, double mapScale)
            => QueryRestriction.Or(
                items
                    .Where(i => i?.Renderer is not null)
                    .Where(i => i is not IScaledependent scaledependent || scaledependent.IsActive(mapScale))
                    .Select(i => i.Renderer is IQueryRestrictionRenderer restrictionRenderer
                        ? restrictionRenderer.GetQueryRestriction(layer, mapScale)
                        : QueryRestriction.AllFeatures));
    }
}

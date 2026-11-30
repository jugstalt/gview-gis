#nullable enable

using gView.Framework.Cartography.Rendering.Abstractions;

namespace gView.Framework.Cartography.Rendering.Extensions;

internal static class ScaledependentExtensions
{
    /// <summary>
    /// Same rule as the scale renderers draw: a bound &lt;= 1 is open.
    /// An unknown map scale (&lt;= 0) counts every item as active.
    /// </summary>
    public static bool IsActive(this IScaledependent item, double mapScale)
        => mapScale <= 0
        || (!(item.MinimumScale > 1 && item.MinimumScale > mapScale)
            && !(item.MaximumScale > 1 && item.MaximumScale < mapScale));
}

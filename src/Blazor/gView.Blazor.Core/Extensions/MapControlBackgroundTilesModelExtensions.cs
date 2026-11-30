using gView.Blazor.Core.Models;
using System;

namespace gView.Blazor.Core.Extensions;

static public class MapControlBackgroundTilesModelExtensions
{
    /// <summary>The opacity the background map starts with: the configured one, at least 0.1 (0 = not configured)</summary>
    static public double InitialOpacity(this MapControlBackgroundTilesModel tiles)
        => Math.Max(tiles.Opacity, 0.1);
}

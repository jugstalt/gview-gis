#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace gView.Framework.Cartography.Rendering.TileScales
{
    /// <summary>
    /// One fixed tile scale and the scale range a renderer for this level is drawn in.
    /// The boundary between two neighbour levels is their geometric mean, so every map
    /// scale belongs to the nearest level: no gaps, no double drawing and no rounding
    /// issues at the tile scale itself. The outermost levels are open (0).
    /// </summary>
    /// <param name="Scale">tile scale denominator, eg. 1000 for 1:1000</param>
    /// <param name="MinimumScale">smallest denominator (largest scale) the level is drawn at, 0 = open</param>
    /// <param name="MaximumScale">largest denominator (smallest scale) the level is drawn at, 0 = open</param>
    public record TileScaleLevel(double Scale, double MinimumScale, double MaximumScale)
    {
        public static IReadOnlyList<TileScaleLevel> Create(IEnumerable<double>? scales)
        {
            var sorted = (scales ?? [])
                .Where(s => s > 0 && !double.IsNaN(s) && !double.IsInfinity(s))
                .Distinct()
                .OrderBy(s => s)
                .ToArray();

            var levels = new List<TileScaleLevel>(sorted.Length);
            for (int i = 0; i < sorted.Length; i++)
            {
                levels.Add(new TileScaleLevel(
                    sorted[i],
                    i == 0 ? 0 : Boundary(sorted[i - 1], sorted[i]),
                    i == sorted.Length - 1 ? 0 : Boundary(sorted[i], sorted[i + 1])));
            }

            return levels;
        }

        /// <summary>
        /// Geometric mean, rounded to an integer denominator (the renderer group UI
        /// edits integer scales).
        /// </summary>
        public static double Boundary(double scale1, double scale2)
            => Math.Round(Math.Sqrt(scale1 * scale2));

        /// <summary>
        /// Is the tile scale itself inside a min/max range, eg. the visibility range of a
        /// layer. Values &lt;= 1 are open, like everywhere else in gView.
        /// </summary>
        public bool IsInside(double minimumScale, double maximumScale)
            => (minimumScale <= 1 || Scale >= minimumScale)
            && (maximumScale <= 1 || Scale <= maximumScale);

        public bool HasRange(double minimumScale, double maximumScale)
            => SameScale(MinimumScale, minimumScale) && SameScale(MaximumScale, maximumScale);

        public bool IsScale(double scale) => SameScale(Scale, scale);

        public override string ToString()
            => $"{FormatScale(Scale)} ({FormatRange(MinimumScale, MaximumScale)})";

        public static string FormatScale(double scale)
            => $"1:{scale.ToString("#,0", CultureInfo.CurrentCulture)}";

        public static string FormatRange(double minimumScale, double maximumScale)
            => $"{(minimumScale > 0 ? FormatScale(minimumScale) : "…")} – {(maximumScale > 0 ? FormatScale(maximumScale) : "…")}";

        internal static bool SameScale(double s1, double s2)
            => s1 <= 0 || s2 <= 0
                ? s1 <= 0 && s2 <= 0
                : Math.Abs(s1 - s2) <= Math.Max(0.5, Math.Max(s1, s2) * 1e-9);
    }
}

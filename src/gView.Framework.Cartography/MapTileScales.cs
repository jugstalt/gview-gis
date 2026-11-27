#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace gView.Framework.Cartography
{
    /// <summary>
    /// The fixed scales a map is designed for when it is rendered into a tile cache
    /// ("Tile scales" in the Carto map settings). Stored in the map document; it is a
    /// design aid for the cartographer and independent of the TileServiceMetadata of a
    /// published service.
    /// </summary>
    public static class MapTileScales
    {
        // OGC WMTS GoogleMapsCompatible, zoom 0 (0.28 mm pixel)
        private const double WebMercatorZoom0 = 559082264.0287178;

        public static readonly double[] OrtsplanPreset =
            [1000000, 500000, 250000, 100000, 50000, 25000, 10000, 5000, 2500, 1000];

        public static double[] WebMercatorPreset(int fromZoom = 0, int toZoom = 21)
            => Enumerable.Range(fromZoom, toZoom - fromZoom + 1)
                         .Select(z => Math.Round(WebMercatorZoom0 / Math.Pow(2, z), 3))
                         .ToArray();

        /// <summary>
        /// Positive, distinct scale denominators, sorted descending (small scale first).
        /// </summary>
        public static double[] Normalize(IEnumerable<double>? scales)
            => (scales ?? [])
                .Where(s => s > 0 && !double.IsNaN(s) && !double.IsInfinity(s))
                .Distinct()
                .OrderByDescending(s => s)
                .ToArray();

        /// <summary>
        /// Parses scales separated by newlines, ';' or ',' (an optional "1:" prefix and the
        /// thousands separators "." / "'" / " " are accepted, decimals use ".").
        /// Returns the invalid tokens in <paramref name="invalid"/>.
        /// </summary>
        public static double[] Parse(string? text, out string[] invalid)
        {
            var result = new List<double>();
            var invalidTokens = new List<string>();

            foreach (var raw in (text ?? "").Split(['\n', '\r', ';', ','], StringSplitOptions.RemoveEmptyEntries))
            {
                var token = raw.Trim();
                if (token.Length == 0)
                {
                    continue;
                }

                if (token.StartsWith("1:"))
                {
                    token = token.Substring(2).Trim();
                }

                token = token.Replace("'", "").Replace(" ", "").Replace(" ", "");

                if (IsThousandsGrouped(token))
                {
                    token = token.Replace(".", "");
                }

                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0)
                {
                    result.Add(value);
                }
                else
                {
                    invalidTokens.Add(raw.Trim());
                }
            }

            invalid = invalidTokens.ToArray();
            return Normalize(result);
        }

        public static string ToText(IEnumerable<double>? scales)
            => String.Join(Environment.NewLine, Normalize(scales).Select(s => s.ToString(CultureInfo.InvariantCulture)));

        internal static string ToPersistString(IEnumerable<double>? scales)
            => String.Join(";", Normalize(scales).Select(s => s.ToString("R", CultureInfo.InvariantCulture)));

        internal static double[] FromPersistString(string? value)
            => Normalize((value ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0));

        // "1.000.000" or "25.000" (german thousands grouping), but not "1.5"
        private static bool IsThousandsGrouped(string token)
        {
            var parts = token.Split('.');
            return parts.Length > 1
                && parts[0].Length is >= 1 and <= 3
                && parts.Skip(1).All(p => p.Length == 3 && p.All(char.IsDigit));
        }
    }
}

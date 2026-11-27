#nullable enable

using gView.Framework.Core.Carto;
using gView.Framework.Core.Common;
using gView.Framework.Core.Symbology;
using gView.Framework.Symbology;
using System;

namespace gView.Framework.Cartography.Extensions
{
    /// <summary>
    /// Result of <see cref="SymbolScaleExtensions.ScaleSymbol"/>.
    /// </summary>
    /// <param name="Symbol">the scaled copy, the original symbol is not changed</param>
    /// <param name="Limited">number of line widths/symbol sizes that hit a limit (min/max of the symbol, 1 px)</param>
    public record SymbolScaleResult(ISymbol Symbol, int Limited);

    static public class SymbolScaleExtensions
    {
        public static readonly float[] Presets = [0.5f, 0.75f, 1.25f, 1.5f, 2f];

        /// <summary>
        /// Scales all sizes of a symbol (line widths, point/symbol sizes, offsets, font sizes,
        /// also in symbol collections) by a factor. Uses the reference scale clone of the
        /// renderer (<c>Clone(CloneOptions)</c>) with a helper display, so every symbol type
        /// scales the same way as it does when drawn at a reference scale, including the
        /// min/max limits of the symbol. Widths in map units (eg. meters) are multiplied
        /// directly. Pixel widths and sizes are rounded to 0.1.
        /// </summary>
        static public SymbolScaleResult ScaleSymbol(this ISymbol symbol, float factor)
        {
            ArgumentNullException.ThrowIfNull(symbol);

            if (factor <= 0 || float.IsNaN(factor) || float.IsInfinity(factor))
            {
                throw new ArgumentException("Scale factor must be greater than 0");
            }

            int limited = 0;
            var scaled = Scale(symbol, factor, CreateOptions(factor), ref limited);

            return new SymbolScaleResult(scaled, limited);
        }

        #region Helper

        private static CloneOptions CreateOptions(float factor)
        {
            var display = new Display(null)
            {
                MapUnits = GeoUnits.Meters,
                Dpi = 96.0
            };
            display.MapScale = 1000.0;
            display.ReferenceScale = 1000.0 * factor;

            return new CloneOptions(display, applyRefScale: true);
        }

        private static ISymbol Scale(ISymbol symbol, float factor, CloneOptions options, ref int limited)
        {
            switch (symbol)
            {
                case ISymbolCollection collection:
                    {
                        var result = new SymbolCollection();
                        foreach (var item in collection.Symbols)
                        {
                            if (item?.Symbol is null)
                            {
                                continue;
                            }

                            result.AddSymbol(Scale(item.Symbol, factor, options, ref limited), item.Visible);
                        }
                        result.LegendLabel = symbol.LegendLabel;
                        return result;
                    }

                case IPenWidth penWidth when penWidth.PenWidthUnit != DrawingUnit.Pixel:
                    {
                        // map units: the render clone would convert into pixels
                        var result = (ISymbol)symbol.Clone();
                        ((IPenWidth)result).PenWidth = penWidth.PenWidth * factor;
                        return result;
                    }

                case SimpleFillSymbol fillSymbol:
                    {
                        // the render clone only keeps fill color and outline
                        var result = (SimpleFillSymbol)fillSymbol.Clone();
                        if (fillSymbol.OutlineSymbol is not null)
                        {
                            result.OutlineSymbol = Scale(fillSymbol.OutlineSymbol, factor, options, ref limited);
                        }
                        return result;
                    }

                default:
                    {
                        if (symbol.Clone(options) is not ISymbol result)
                        {
                            return (ISymbol)symbol.Clone();
                        }

                        if (symbol is IOutlineSymbol outlineSymbol && outlineSymbol.OutlineSymbol is not null
                            && result is IOutlineSymbol resultOutline)
                        {
                            resultOutline.OutlineSymbol = Scale(outlineSymbol.OutlineSymbol, factor, options, ref limited);
                        }

                        if (symbol is IPenWidth sourceWidth && result is IPenWidth resultWidth && sourceWidth.PenWidth > 0)
                        {
                            resultWidth.PenWidth = Round(resultWidth.PenWidth);
                            if (IsLimited(sourceWidth.PenWidth * factor, resultWidth.PenWidth))
                            {
                                limited++;
                            }
                        }

                        if (symbol is ISymbolSize sourceSize && result is ISymbolSize resultSize && sourceSize.SymbolSize > 0)
                        {
                            resultSize.SymbolSize = Round(resultSize.SymbolSize);
                            if (IsLimited(sourceSize.SymbolSize * factor, resultSize.SymbolSize))
                            {
                                limited++;
                            }
                        }

                        return result;
                    }
            }
        }

        private static float Round(float value) => (float)Math.Round(value, 1, MidpointRounding.AwayFromZero);

        private static bool IsLimited(float expected, float actual)
            => Math.Abs(expected - actual) > 0.051f;

        #endregion
    }
}

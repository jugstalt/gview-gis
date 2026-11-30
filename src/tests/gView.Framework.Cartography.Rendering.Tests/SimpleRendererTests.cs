using gView.Framework.Cartography.Extensions;
using gView.Framework.Core.Symbology;
using gView.Framework.Symbology;

namespace gView.Framework.Cartography.Rendering.Tests;

public class SimpleRendererTests
{
    [Fact]
    public void SetSymbol_ScaledFromPrivateCopy_OriginalSurvivesReleaseOfReplacedSymbols()
    {
        // the scale bar previews every step from the original; the renderer releases
        // (disposes the pen of) a symbol when it is replaced, so the original must be a copy
        var symbol = new SimpleLineSymbol { PenWidth = 4 };
        var renderer = new SimpleRenderer { Symbol = symbol };
        var original = (ISymbol)symbol.Clone();

        foreach (var factor in new[] { 1.05f, 1.1f, 1.15f, 1.1f })
        {
            var current = renderer.LegendItem(0)!;
            renderer.SetSymbol(current, original.ScaleSymbol(factor).Symbol);

            Assert.Equal(4f * factor, ((SimpleLineSymbol)renderer.Symbol).PenWidth, 1);
        }

        Assert.Equal(4f, ((SimpleLineSymbol)original).PenWidth);
    }
}

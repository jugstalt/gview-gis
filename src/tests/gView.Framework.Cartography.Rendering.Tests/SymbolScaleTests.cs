using gView.Framework.Cartography.Extensions;
using gView.Framework.Core.Symbology;
using gView.Framework.Symbology;
using gView.GraphicsEngine;

namespace gView.Framework.Cartography.Rendering.Tests;

public class SymbolScaleTests
{
    [Fact]
    public void LineSymbol_WidthIsScaledAndRounded()
    {
        var symbol = new SimpleLineSymbol { PenWidth = 3, DashStyle = LineDashStyle.Dash };

        var result = symbol.ScaleSymbol(0.75f);

        var scaled = Assert.IsType<SimpleLineSymbol>(result.Symbol);
        Assert.Equal(2.3f, scaled.PenWidth, 3);      // 2.25 → 2.3
        Assert.Equal(LineDashStyle.Dash, scaled.DashStyle);
        Assert.Equal(3f, symbol.PenWidth);            // original unchanged
        Assert.Equal(0, result.Limited);
    }

    [Fact]
    public void LineSymbol_OnePixelLimit_IsReported()
    {
        var result = new SimpleLineSymbol { PenWidth = 1 }.ScaleSymbol(0.5f);

        Assert.Equal(1f, ((SimpleLineSymbol)result.Symbol).PenWidth);
        Assert.Equal(1, result.Limited);
    }

    [Fact]
    public void LineSymbol_MapUnits_IsMultipliedDirectly()
    {
        var symbol = new SimpleLineSymbol { PenWidth = 4, PenWidthUnit = DrawingUnit.Meters };

        var scaled = (SimpleLineSymbol)symbol.ScaleSymbol(0.5f).Symbol;

        Assert.Equal(2f, scaled.PenWidth);
        Assert.Equal(DrawingUnit.Meters, scaled.PenWidthUnit);
    }

    [Fact]
    public void PointSymbol_SizeAndOffsetsAreScaled()
    {
        var symbol = new SimplePointSymbol { SymbolSize = 8, HorizontalOffset = 4 };

        var scaled = (SimplePointSymbol)symbol.ScaleSymbol(1.5f).Symbol;

        Assert.Equal(12f, scaled.SymbolSize, 3);
        Assert.Equal(6f, scaled.HorizontalOffset, 3);
    }

    [Fact]
    public void Collection_AllPartsAreScaled_VisibilityKept()
    {
        var collection = new SymbolCollection();
        collection.AddSymbol(new SimpleLineSymbol { PenWidth = 6, Color = ArgbColor.Red }, true);
        collection.AddSymbol(new SimpleLineSymbol { PenWidth = 4, Color = ArgbColor.Yellow }, false);
        collection.LegendLabel = "Autobahn";

        var scaled = Assert.IsType<SymbolCollection>(collection.ScaleSymbol(0.5f).Symbol);

        Assert.Equal([3f, 2f], scaled.Symbols.Select(s => ((SimpleLineSymbol)s.Symbol).PenWidth));
        Assert.Equal([true, false], scaled.Symbols.Select(s => s.Visible));
        Assert.Equal("Autobahn", scaled.LegendLabel);
    }

    [Fact]
    public void FillSymbol_OutlineIsScaled_FillKept()
    {
        var symbol = new SimpleFillSymbol
        {
            FillColor = ArgbColor.Green,
            OutlineSymbol = new SimpleLineSymbol { PenWidth = 2 }
        };

        var scaled = (SimpleFillSymbol)symbol.ScaleSymbol(2f).Symbol;

        Assert.Equal(ArgbColor.Green.ToArgb(), scaled.FillColor.ToArgb());
        Assert.Equal(4f, ((SimpleLineSymbol)scaled.OutlineSymbol!).PenWidth);
    }

    [Fact]
    public void TextSymbol_FontSizeIsScaled()
    {
        var symbol = new SimpleTextSymbol { Font = Current.Engine.CreateFont("Arial", 10) };

        var scaled = (SimpleTextSymbol)symbol.ScaleSymbol(1.5f).Symbol;

        Assert.Equal(15f, scaled.Font.Size, 1);
    }

    [Fact]
    public void Preview_FromPrivateCopy_SurvivesRendererReleasingReplacedSymbols()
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

    [Fact]
    public void InvalidFactor_Throws()
    {
        Assert.Throws<ArgumentException>(() => new SimpleLineSymbol().ScaleSymbol(0));
    }
}

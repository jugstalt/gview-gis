namespace gView.Framework.Cartography.Tests;

public class MapTileScalesTests
{
    [Theory]
    [InlineData("1000\n2500\r\n5000", new double[] { 5000, 2500, 1000 })]
    [InlineData("1:25.000; 1:1.000.000", new double[] { 1000000, 25000 })]
    [InlineData("25'000, 25 000, 25000", new double[] { 25000 })]
    [InlineData("1066.364", new double[] { 1066.364 })]
    public void Parse_ScalesInAnyNotation_SortedDescendingWithoutDuplicates(string text, double[] expected)
    {
        var scales = MapTileScales.Parse(text, out var invalid);

        Assert.Equal(expected, scales);
        Assert.Empty(invalid);
    }

    [Fact]
    public void Parse_InvalidTokens_AreReported()
    {
        var scales = MapTileScales.Parse("1000\nabc\n-5", out var invalid);

        Assert.Equal([1000], scales);
        Assert.Equal(["abc", "-5"], invalid);
    }

    [Theory]
    [InlineData(1414.0, 1000.0, 2500.0)]      // zoomed out from 1:1000 → next level out
    [InlineData(1768.0, 2500.0, 1000.0)]      // zoomed in from 1:2500 → next level in
    [InlineData(3000.0, null, 5000.0)]      // no previous scale (scale set, first view) → next level out
    [InlineData(3000.0, 3000.0, null)]      // pan / scale unchanged → no snap
    [InlineData(1732.0, 1740.0, null)]      // pan at a scale the background can't leave (fixed zoom levels) → no snap
    [InlineData(1005.0, 2500.0, null)]      // already a tile scale (within 1 %)
    [InlineData(9000.0, 5000.0, null)]      // zoomed out beyond the outermost level → free
    [InlineData(500.0, 1000.0, null)]       // zoomed in beyond the innermost level → free
    public void SnapScale_ZoomDirection_PicksTheNextLevel(double current, double? previous, double? expected)
    {
        Assert.Equal(expected, MapTileScales.SnapScale([1000, 2500, 5000], current, previous));
    }

    [Theory]
    [InlineData(1580, 1000)]
    [InlineData(1582, 2500)]
    [InlineData(100, 1000)]
    [InlineData(1e7, 5000)]
    public void CurrentLevel_UsesGeometricMeanBoundaries(double scale, double expected)
    {
        Assert.Equal(expected, MapTileScales.CurrentLevel([1000, 2500, 5000], scale));
    }
}

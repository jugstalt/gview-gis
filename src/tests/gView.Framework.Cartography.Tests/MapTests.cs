namespace gView.Framework.Cartography.Tests;

public class MapTests
{
    [Fact]
    public void TileScales_AreNormalizedAndCloned()
    {
        var map = new Map { TileScales = [1000, 5000, 1000, -1], SnapToTileScales = true };

        Assert.Equal([5000, 1000], map.TileScales);
        var clone = (Map)map.Clone();
        Assert.Equal([5000, 1000], clone.TileScales);
        Assert.True(clone.SnapToTileScales);
    }
}

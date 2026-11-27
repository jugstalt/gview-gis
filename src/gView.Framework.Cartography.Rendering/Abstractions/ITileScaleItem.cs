namespace gView.Framework.Cartography.Rendering.Abstractions
{
    /// <summary>
    /// A scale dependent renderer item that was created for one fixed tile scale
    /// (map "Tile scales"). <see cref="TileScale"/> is the scale denominator of that
    /// level, 0 when the item is not bound to a tile scale.
    /// </summary>
    public interface ITileScaleItem
    {
        double TileScale { get; set; }
    }
}

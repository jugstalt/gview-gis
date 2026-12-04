namespace gView.Cmd.TileCache.Lib;

/// <summary>What TileCache.Render does with the tiles of the area (ADR 0013)</summary>
public enum TileCacheAction
{
    /// <summary>Renders only tiles that aren't there</summary>
    Render,
    /// <summary>Drops the tiles (invalidate, access type TileCache) and renders them again</summary>
    Refresh,
    /// <summary>Drops the tiles; the server renders them on the next request if it renders on the fly</summary>
    Invalidate
}

public enum TileCacheClipType
{
    Copy,
    Cut,
    List
}

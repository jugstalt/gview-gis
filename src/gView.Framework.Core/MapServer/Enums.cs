using System;

namespace gView.Framework.Core.MapServer
{

    public enum MapServiceType { MXL, SVC, GDI, Folder }

    public enum MapServiceStatus
    {
        Running = 0,
        Stopped = 1,
        Idle = 2
    }

    [Flags]
    public enum AccessTypes
    {
        None = 0,
        Map = 1,
        Query = 2,
        Edit = 4,
        Network = 16,
        /// <summary>Drop tiles of the tile cache (invalidate), e.g. by gView.Pipe's Seed Tile Cache (ADR 0013)</summary>
        TileCache = 32
    }

    public enum FolderAccessTypes
    {
        None = 0,
        Map = 1,
        Query = 2,
        Edit = 4,
        Publish = 8,
        Network = 16,
        TileCache = 32
    }
}

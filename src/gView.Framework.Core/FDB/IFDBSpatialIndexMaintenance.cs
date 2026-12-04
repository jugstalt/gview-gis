using gView.Framework.Core.Data;
using gView.Framework.Core.Geometry;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace gView.Framework.Core.FDB
{
    /// <summary>
    /// Creates and maintains the spatial index of a feature class in a gView feature database:
    /// the gView BinaryTree2 of the classic storage, or the database's own index of a native
    /// storage (PostGIS GiST, SQL Server grid, SpatiaLite / GeoPackage R-Tree). Tools and the
    /// Pipe nodes use it instead of the provider specific methods.
    /// </summary>
    public interface IFDBSpatialIndexMaintenance
    {
        /// <summary>The state of the spatial index of a feature class; <c>null</c> if the feature class is unknown.</summary>
        Task<FdbSpatialIndexInfo> SpatialIndexInfo(string fcName);

        /// <summary>
        /// Sets the index definition: bounds and levels of the BinaryTree2, or the native index of
        /// the storage. Features that are already stored keep their node ids: call
        /// <see cref="RebuildSpatialIndex"/> for a feature class that has features.
        /// <paramref name="bounds"/> may be empty only for a native index that doesn't need them.
        /// <paramref name="levels"/> 0 takes <see cref="AutoSpatialIndexLevels"/> for an unknown count.
        /// </summary>
        Task<bool> ApplySpatialIndex(string fcName, IEnvelope bounds, int levels);

        /// <summary>
        /// Calculates the extent of the feature class and rebuilds its index from the stored features.
        /// Empty <paramref name="bounds"/> take the calculated extent, <paramref name="levels"/> 0 the
        /// count of the features (<see cref="AutoSpatialIndexLevels"/>).
        /// </summary>
        Task<bool> RebuildSpatialIndex(string fcName, IEnvelope bounds, int levels,
            IProgress<FdbSpatialIndexProgress> progress = null, CancellationToken cancellationToken = default);

        /// <summary>Extends the stored extent of the feature class by <paramref name="envelope"/>, without reading the features.</summary>
        Task<bool> ExtendFeatureClassExtent(string fcName, IEnvelope envelope);

        /// <summary>Levels of a BinaryTree2 for about <paramref name="featureCount"/> features; 0 or less means unknown.</summary>
        int AutoSpatialIndexLevels(long featureCount);

        string LastErrorMessage { get; }
    }

    /// <summary>The spatial index of an FDB feature class.</summary>
    public sealed class FdbSpatialIndexInfo
    {
        public GeometryStorageType StorageType { get; init; }

        /// <summary>True if the index is defined: a BinaryTree2 with bounds, or the native index of the storage.</summary>
        public bool Exists { get; init; }

        /// <summary>True if features outside <see cref="Bounds"/> make the index slow: the BinaryTree2 and the SQL Server geometry grid.</summary>
        public bool HasFixedBounds { get; init; }

        /// <summary>The bounds of the index; an empty envelope or <c>null</c> if there are none.</summary>
        public IEnvelope Bounds { get; init; }

        /// <summary>The levels of the BinaryTree2; 0 for a native index.</summary>
        public int Levels { get; init; }
    }

    /// <summary>Progress of <see cref="IFDBSpatialIndexMaintenance.RebuildSpatialIndex"/>.</summary>
    public sealed record FdbSpatialIndexProgress(string Phase, long Position, long Count);
}

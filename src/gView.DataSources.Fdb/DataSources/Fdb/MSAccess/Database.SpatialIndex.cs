using gView.DataSources.Fdb.Extensions;
using gView.Framework.Core.Data;
using gView.Framework.Core.FDB;
using gView.Framework.Core.Geometry;
using gView.Framework.Data;
using gView.Framework.Geometry;
using System;
using System.Data;
using System.Threading;
using System.Threading.Tasks;

namespace gView.DataSources.Fdb.MSAccess
{
    // IFDBSpatialIndexMaintenance: one way to create and rebuild the index of a feature class for every storage
    public abstract partial class AccessFDB
    {
        private const int SpatialIndexMaxPerNode = 500;
        private const double SpatialIndexSplitRatio = 0.55;

        /// <summary>The deepest BinaryTree2 the node ids of the provider can hold.</summary>
        virtual protected int MaxSpatialIndexLevels => 30;

        public int AutoSpatialIndexLevels(long featureCount)
        {
            if (featureCount <= 0)
            {
                return Math.Min(16, MaxSpatialIndexLevels);
            }

            // about MaxPerNode features in a leaf of an even tree, two levels of reserve for clusters
            int levels = (int)Math.Ceiling(Math.Log2(Math.Max(1.0, featureCount / (double)SpatialIndexMaxPerNode))) + 2;
            return Math.Clamp(levels, 8, MaxSpatialIndexLevels);
        }

        async public Task<FdbSpatialIndexInfo> SpatialIndexInfo(string fcName)
        {
            if (_conn == null)
            {
                _errMsg = "No Connection...";
                return null;
            }

            fcName = OriginFcName(fcName);
            DataTable tab = await _conn.Select("*", TableName("FDB_FeatureClasses"), DbColName("Name") + "='" + fcName + "'");
            if (tab == null || tab.Rows.Count != 1)
            {
                _errMsg = tab == null ? _conn.errorMessage : "Can't find featureclass '" + fcName + "'";
                return null;
            }

            DataRow row = tab.Rows[0];
            string si = (row["SI"] == DBNull.Value ? "" : Convert.ToString(row["SI"])).ToLowerInvariant();
            GeometryStorageType storage = ReadGeometryStorage(row);
            IEnvelope bounds = ReadSpatialIndexBounds(row);

            return storage switch
            {
                GeometryStorageType.PostGis => new FdbSpatialIndexInfo { StorageType = storage, Exists = si == "postgis" },
                GeometryStorageType.SqlServerGeometry => new FdbSpatialIndexInfo
                {
                    StorageType = storage, Exists = si == "msgeometry", HasFixedBounds = true, Bounds = bounds
                },
                GeometryStorageType.SqlServerGeography => new FdbSpatialIndexInfo { StorageType = storage, Exists = si == "msgeography" },
                GeometryStorageType.SpatiaLite or GeometryStorageType.GeoPackage
                    => new FdbSpatialIndexInfo { StorageType = storage, Exists = si == "spatialite" || si == "geopackage" },
                _ => new FdbSpatialIndexInfo
                {
                    StorageType = storage,
                    Exists = (si == "binarytree2" || si == "binarytree") && !Envelope.IsNull(bounds),
                    HasFixedBounds = true,
                    Bounds = bounds,
                    Levels = row.GetInt32("MaxLevels", 0)
                }
            };
        }

        async public Task<bool> ApplySpatialIndex(string fcName, IEnvelope bounds, int levels)
        {
            FdbSpatialIndexInfo info = await SpatialIndexInfo(fcName);
            if (info == null)
            {
                return false;
            }
            fcName = OriginFcName(fcName);

            if (info.StorageType.IsDatabaseNative())
            {
                if (info.HasFixedBounds && Envelope.IsNull(bounds))
                {
                    _errMsg = "The spatial index of '" + fcName + "' needs bounds";
                    return false;
                }
                return await CreateNativeSpatialIndexAsync(fcName, NativeSpatialIndexDef(info.StorageType, bounds, levels));
            }

            if (Envelope.IsNull(bounds))
            {
                _errMsg = "The spatial index of '" + fcName + "' needs bounds";
                return false;
            }
            if (levels <= 0)
            {
                levels = AutoSpatialIndexLevels(0);
            }
            if (!await SetSpatialIndexBounds(fcName, "BinaryTree2", bounds, SpatialIndexSplitRatio, SpatialIndexMaxPerNode, Math.Min(levels, MaxSpatialIndexLevels)))
            {
                return false;
            }

            // a cached tree of another definition would place the next features wrong
            await IncSpatialIndexVersion(fcName);
            _spatialSearchTrees.Remove(fcName);
            return true;
        }

        async public Task<bool> RebuildSpatialIndex(string fcName, IEnvelope bounds, int levels,
            IProgress<FdbSpatialIndexProgress> progress = null, CancellationToken cancellationToken = default)
        {
            FdbSpatialIndexInfo info = await SpatialIndexInfo(fcName);
            if (info == null)
            {
                return false;
            }
            fcName = OriginFcName(fcName);

            progress?.Report(new FdbSpatialIndexProgress("Calculate extent", 0, 0));
            if (!await CalculateExtent(fcName))
            {
                return false;
            }
            cancellationToken.ThrowIfCancellationRequested();

            if (Envelope.IsNull(bounds))
            {
                bounds = await QueryExtent(fcName);
                if (Envelope.IsNull(bounds))
                {
                    // no features: nothing to index; a native index that needs no bounds is still created
                    return info.HasFixedBounds || await ApplySpatialIndex(fcName, null, levels);
                }
            }

            if (info.StorageType.IsDatabaseNative())
            {
                progress?.Report(new FdbSpatialIndexProgress("Rebuild index", 0, 1));
                bool ok = await CreateNativeSpatialIndexAsync(fcName, NativeSpatialIndexDef(info.StorageType, bounds, levels));
                progress?.Report(new FdbSpatialIndexProgress("Rebuild index", 1, 1));
                return ok;
            }

            if (levels <= 0)
            {
                levels = AutoSpatialIndexLevels(await CountFeatures(fcName));
            }
            levels = Math.Min(levels, MaxSpatialIndexLevels);

            // the definition first: the rebuild needs a BinaryTree2 to place the features in
            if (!await SetSpatialIndexBounds(fcName, "BinaryTree2", bounds, SpatialIndexSplitRatio, SpatialIndexMaxPerNode, levels))
            {
                return false;
            }
            _spatialSearchTrees.Remove(fcName);

            long lastReported = -1;
            bool rebuilt = await RebuildSpatialIndexDef(fcName, new BinaryTreeDef(bounds, levels, SpatialIndexMaxPerNode, SpatialIndexSplitRatio), (sender, args) =>
            {
                // the exception ends the rebuild; it reports false and the token is checked below
                cancellationToken.ThrowIfCancellationRequested();
                if (progress == null)
                {
                    return;
                }

                (string phase, long position, long count) = args switch
                {
                    UpdateSICalculateNodes calculate => ("Calculate index", calculate.Pos, calculate.Count),
                    UpdateSIUpdateNodes update => ("Update index", update.Pos, update.Count),
                    _ => ((string)null, 0L, 0L)
                };
                // one report per thousandth, not per feature
                long step = Math.Max(1, count / 1000);
                if (phase != null && (position % step == 0 || position == count) && position != lastReported)
                {
                    lastReported = position;
                    progress.Report(new FdbSpatialIndexProgress(phase, position, count));
                }
            });
            cancellationToken.ThrowIfCancellationRequested();
            return rebuilt;
        }

        async public Task<bool> ExtendFeatureClassExtent(string fcName, IEnvelope envelope)
        {
            if (Envelope.IsNull(envelope))
            {
                return true;
            }

            fcName = OriginFcName(fcName);
            IEnvelope extent = await QueryExtent(fcName);
            Envelope extended = new Envelope(envelope);
            if (!Envelope.IsNull(extent))
            {
                extended.Union(extent);
            }
            return await SetFeatureclassExtent(fcName, extended);
        }

        static private ISpatialIndexDef NativeSpatialIndexDef(GeometryStorageType storage, IEnvelope bounds, int levels)
            => new gViewSpatialIndexDef(bounds ?? new Envelope(), levels > 0 ? levels : 30) { StorageType = storage };
    }
}

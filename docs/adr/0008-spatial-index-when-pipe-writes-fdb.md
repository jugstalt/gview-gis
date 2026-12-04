---
status: accepted
---

# Spatial index when Pipe writes a gView FDB

The Pipe nodes Feature Class, Copy Feature Class and Write Features (ADR 0004) created feature classes in a gView feature database with `IFeatureDatabase.CreateFeatureClass` only. That leaves `SI`, the bounds and `MaxLevels` of `FDB_FeatureClasses` empty: with the classic storage there is no BinaryTree2, every feature gets the node id 0, and the feature class has no extent; with PostGIS and SQL Server storage no native index is created either. Map queries then read the whole table. The command line tools did it right (`FDB.CreateFeatureClass` with a `BinaryTreeDef`, `FdbImport` with `BinaryTree2Builder`), each with its own switch over the storage types and casts to `pgFDB` and `SqlFDB`.

## Decisions

- **`IFDBSpatialIndexMaintenance`** in `gView.Framework.Core/FDB`, implemented once by `AccessFDB` (so by the SQLite, PostgreSQL and SQL Server FDB): `SpatialIndexInfo` (storage, exists, fixed bounds, bounds, levels), `ApplySpatialIndex` (BinaryTree2 bounds and levels, or the native index of the storage through `CreateNativeSpatialIndexAsync`), `RebuildSpatialIndex` (calculate the extent, then the definition and `RebuildSpatialIndexDef`, or the native index; with progress and cancellation), `ExtendFeatureClassExtent` and `AutoSpatialIndexLevels`. A new interface instead of new members of `IFDBDatabase`, which would break every implementation. `FDB.CreateFeatureClass` (`gView.Cmd.Fdb.Lib`) uses it instead of its own switch; that also stops it from writing a BinaryTree2 definition over the R-Tree marker of SpatiaLite and GeoPackage storage.
- **Applying a definition invalidates the cached tree** (`IncSpatialIndexVersion`): `SetSpatialIndexBounds` alone left a tree of the old bounds in `_spatialSearchTrees`.
- **Levels follow the count**: `ceil(log2(count / 500)) + 2`, between 8 and 30 (62 on SQL Server, whose `FDB_NID` is a bigint); 16 when the count is unknown. Inserts place a feature as deep as its envelope fits, so points always reach the deepest level: the 30 levels of `FdbImport` only work there because its builder splits adaptively. MaxPerNode 500 and split ratio 0.55 are fixed.
- **When a feature class is created** (Feature Class Create / Create if not exists, Copy Create / Replace) the bounds come from the parameter *Index bounds*, else the index of a gView FDB source of the same storage and srs (Copy), else the extent of the source (Copy, same srs), else the default of the dataset. Without bounds a BinaryTree2 (or SQL Server geometry grid) stays undefined; a native index that needs no bounds (PostGIS, SQL Server geography, SpatiaLite, GeoPackage) is created at once. Create if not exists leaves an existing feature class as it is.
- **After writing** (Write Features Insert / Update / Upsert, Copy) the parameter *Spatial index* decides: **Auto** rebuilds when the feature class has no index or the written envelope lies outside fixed bounds, and otherwise only extends the stored extent by the written envelope (no scan of the table); **Always** rebuilds, **Never** extends the extent only. A rebuild of Auto takes the bounds of the data and keeps levels set before. Feature classes written by older versions without an index are so repaired by the next write.
- **Rebuild spatial index** is a new operation of Feature Class, with optional bounds and levels. It needs no *Allow schema changes*: it changes no schema.
- The plugin reports the rebuild on the node (`ReportProgress`, gview-pipe ADR 0048) in the phases of `RebuildSpatialIndexDef`. Data sources other than a gView FDB keep their index themselves: index parameters on them give a log warning.

## Consequences

- Concurrent runs: a rebuild changes the node ids while another run may insert with the tree it loaded before; those features end up in the wrong node until the next rebuild. The description of *Always* says so; Auto rebuilds rarely. There is no database lock.
- The extent of a feature class only grows with Auto and Never; deleting features doesn't shrink it until a rebuild.
- `FdbImport` keeps its own `BinaryTree2Builder` path (writing node by node); Copy Feature Class doesn't use it, so a copy without inherited bounds scans the target a second time in the rebuild.
- PostGIS and SQL Server paths are covered only through `CreateNativeSpatialIndexAsync`, which the explorer's *Repair native spatial index* already uses; the tests run against the SQLite FDB with classic storage.

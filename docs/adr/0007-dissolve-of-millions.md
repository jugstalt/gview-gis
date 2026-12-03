---
status: accepted
---

# Dissolve of millions of polygons

A dissolve of the land use of a cadastre as a feature set (ADR 0006: `DU_GST_GST_F_BEN`, 3.1 million polygons of about 18 vertices, 26 groups up to 761,000 each) was stopped after almost four hours. The dissolve united blocks of 1,000 geometries in the order they came: sorted by the group field, but inside a group in the order of the table, so a block held polygons from all over the country. Nothing merged, the partial results were as large as the input, and every level noded millions of vertices again. Measured with 40,000 squares of 32 vertices: in rows 3.3 s, shuffled 23.8 s, of it 19 s in the last union.

## Decisions

- **Morton order per group.** The dissolve keeps the WKB of each geometry of a group with a key along a Morton curve of its centre (cells the size of the first feature around it, so no extent is needed in advance) and unites the group when it ends, sorted by the key: neighbours come into the same block. The buffer is the WKB, about 250 MB for the largest group; when all groups together hold more than 512 MB, the largest one is united early and keeps that partial result.
- **One grid for all unions of a dissolve**, the grid SpatialNET would choose for coordinates ten times as large as the first ones: the borders between the blocks match exactly, so SpatialNET cancels them before the overlay as well (SpatialNET ADR 0056, from `0.10.0-preview.10`: opposite segments of the oriented rings take no part in the noding; the nesting of rings uses an index).
- **Cascade of 16**: the blocks are united in parallel, then 16 results at a time, level by level. A cascade of 4 noded the large results of groups that merge little (the alpine areas border other groups almost only) once per level: 98 s instead of 61 s for 200,000 polygons; all at once was as fast in total, but slower for groups that merge much, and runs on one thread.
- **Threads** (Advanced, Spatial Aggregate, dissolve only): unions at the same time, 0 = all processors.
- The log names every group when it is united ("Uniting 761,167 geometries of Wald"), shown on the node as well (gview-pipe ADR 0048).
- The other operations of Spatial Aggregate and the dissolve of items stay as they are.

## Consequences

- Measured with `RealDissolveBenchmark` on the cadastre (8 cores): all 3.1 million polygons in 36 minutes instead of more than four hours (stopped) with SpatialNET ADR 0056, and in **14 minutes** with ADR 0057 as well (separate parts on the grid pass the overlay, valid results are not normalised again, ring tests with indexes); 6.5 GB peak working set; the shuffled squares in 0.9 s instead of 23.8 s. The large groups take most of it: Wald (578,019) 222 s, LN (761,167) 183 s, Straßenanlage 108 s, Baufläche begrünt 104 s, Gebäude 57 s. Their results stay large (Wald 124 MB of WKB), because they border other groups almost only; the last level unites a few of them on one thread.
- The dissolve holds the WKB of the group being read; a dissolve without Group by of millions of polygons holds all of them (or unites early at 512 MB).
- gView GIS needs SpatialNET `0.10.0-preview.10` in all projects; the plugin and gView share the assembly in one folder.

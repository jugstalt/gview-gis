---
status: accepted
---

# Feature sets: many features through the Pipe nodes without items

Read Features turns every feature into a GeoJSON item (ADR 0004), and Pipe keeps the items of every node in memory until the run ends (gview-pipe ADR 0046). A dissolve of the parcel uses of a cadastre, millions of polygons, read for minutes and needed gigabytes before Spatial Aggregate even started: every coordinate a `JsonArray`, then GeoJSON text, then SpatialNET. Streaming items through the whole engine would touch every node, the history, replay and the editor (gview-pipe ADR 0046 decided against it); the GIS nodes are the ones that see such numbers, so the plugin solves it on its own.

## Decisions

- **A feature set is one item** that stands for many features: `{ type: "FeatureSet", source, … }`. Engine, history and editor see only this small item; plain nodes (If, Set, Code) see it as an item like any other. The Pipe contracts don't change, except the binary store writing piece by piece (gview-pipe ADR 0047).
- **Two sources.**
  - `query`: Read Features with Output *Feature set (read on demand)* gives one set per input item (Match value still works) with its parameters: credential, feature class, where (raw text, never evaluated), fields, filters, order, limit, Target SRS, plus `featureClass` and `srs`. It checks the data source and the filter when it runs, but reads nothing. Every node that takes the set reads it itself, so two nodes behind Read Features read the data source twice.
  - `file`: the features are read already and lie in the binary `features` of the set item, in the binary store of the run; the item has `count`, `srs` and `bbox`. The store deletes them when the run ends.
- **The nodes that take sets**: Spatial Aggregate, Geometry, Spatial Join (main and overlay) and Write Features. They read the features one by one; with a set as input the output is a set again (`file`), with items as before. Items and sets mixed on one port are an error. Several sets on a port are read one after the other as one sequence. Network Trace and Copy Feature Class read their source themselves and stay as they are.
- **Feature Set node** (`7e3c9a51-6d2f-4b8e-a0c4-2f9b1d7e5a38`): *Cache* reads sets once into one file set, *Keep in* memory (up to 2 GB) or the temp folder of the run, so the nodes behind don't read the data source each; *To items* makes GeoJSON items of the features (with *Limit*), e.g. for plain nodes or to look at a few; *From items* makes a file set of items.
- **File format**: internal, it lives only during a run. A header (`GPFS`, version 1), then per feature a marker byte, id and properties as UTF-8 JSON, the srs (0 = none) and the geometry as 2D WKB; a 0 byte ends it. WKB is what both read without GeoJSON in between: gView through `gView.Framework.OGC` (Read and Write Features), SpatialNET through `SpatialNET.IO.Wkb` (the spatial nodes). The bounding box is taken from the WKB while writing. FlatGeobuf was the other choice; it needs another library and a fixed schema for a file nobody else reads.
- **Dissolve over a set** keeps per group its aggregates (computed value by value), a block of up to 1,000 geometries and the unions of the blocks before; a full block is united, 1,000 block unions are united again. When the open blocks of all groups hold more than 100,000 geometries, they are all united early. So the memory holds about the results, not the input.
  - A single `query` set whose Group by fields are all fields of the feature class is read sorted by them (`ORDER BY` in the data source, before the order of the set): a group ends when the next starts and goes out at once. If a group comes again after it ended, the source sorts differently than the values compare (e.g. a case-insensitive collation); the set is read again without sorting.
  - Measured with squares of 32 vertices in 10 groups, Read → Dissolve → Write (SQLite FDB, peak working set): 90,000 as items 60 s and 2.3 GB (the dissolve with one `UnionAll` per group alone 49 s), as feature set 11 s and 150 MB; 250,000 as items 195 s and 6.3 GB, as feature set 33 s and 160 MB; 1,000,000 as feature set 93 s and 220 MB (as items not tried). Uniting in blocks is faster than one union over everything.
  - The other operations (union all, Voronoi, Delaunay, hulls, line merge, polygonize) need all geometries at once; they hold them as SpatialNET geometries, not GeoJSON.
- **Expressions per feature** (Geometry: Distance, Position, Side offset): without `{{ }}` the parameters are evaluated once. Otherwise each feature becomes a small item `{ type, id, geometry: null, properties, srs }` for the evaluation; the geometry goes in as GeoJSON only when an expression mentions `geometry` or `$input`.
- **Write Features with a set** writes in chunks of the batch size. Main gets one item `{ featureClass, mode, written, failed }` instead of the written items; with *Skip item* the Error output gets a set of the failed features, each with the reason in its property `error`. A `query` set of the same credential as the target is read into the temp folder first: a cursor open while writing locks a SQLite file, and other sources the rows being updated.
- **Progress**: the nodes log every 10 seconds and at every new step (count, share of the total, rate, groups, what they do, e.g. "Waiting for the data source to sort by landuse") and the total with the time at the end, and they show the same on the node in the editor (gview-pipe ADR 0048). A query set is counted meanwhile by the data source (`CountFeatures` without filter, else a cursor over the ids), so the share appears without the node waiting; a file set knows its count.
- **Replay**: a `query` set is read again from the data source; a `file` set points into the binary store of a run that has ended, like any binary (gview-pipe ADR 0045): nodes that read it fail. Replay from the node that made it.

## Consequences

- Millions of features go through Read → Dissolve → Write with the memory of the result. Whoever wants to see features in the editor puts *To items* with a *Limit* behind a set.
- A set is read again by every node that takes it; *Cache* when that costs more than the temp folder.
- The history stores the set items, not the features.
- Two credentials pointing to the same database aren't recognized as the same data source when writing a set read from one into the other.
- `FeatureSetBenchmark` in the tests measures Read → Dissolve → Write with `GVIEW_PIPE_BENCH=items|sets` and `GVIEW_PIPE_BENCH_SIZE`.

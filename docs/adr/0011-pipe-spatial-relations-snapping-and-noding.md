---
status: accepted
---

# Pipe: spatial relations, k nearest, snapping and noding

Spatial Join of the Pipe plugin (ADR 0004) joins by **Intersects**, **Within**, **Contains** and **Nearest**. A data check needs more: which parcels only *touch* a road, which lines *cross* a boundary, which zones *overlap* partly, which features are *equal* in two deliveries. And which features have *no* partner at all, e.g. house connections without a main. Nearest finds one feature by comparing every main feature with every overlay feature, which is slow for thousands of each, and can't give the three nearest hydrants. Data from surveys and conversions rarely fits together exactly: lines end a few centimetres before the line they should meet, neighbouring parcels leave slivers, and a network whose lines are not split at their junctions can't be traced (Network Trace needs nodes where lines meet). FME has the SpatialRelator, SpatialFilter, NeighborFinder, Snapper, AnchoredSnapper and Intersector for these jobs. This is step 5 of the roadmap toward FME (step 4 is ADR 0010).

SpatialNET (ADR 0002) already has what is needed: the DE-9IM predicates (`Touches`, `Crosses`, `Overlaps`, `EqualsTopo`, `Covers`, `CoveredBy`), `SnapTo` with the modes Vertices and Ends, `SnapToGrid`, the k nearest of `SpatialIndex`, `Cut` and `Substring`. It has no public noder; noding is built on `Cut`.

## Decisions

### More relations of Join

- *Relation* of Spatial Join (operation Join) gets **Touches**, **Crosses**, **Overlaps**, **Equals**, **Covers** and **Covered by** beside Intersects, Within, Contains and Nearest. They are the predicates of SpatialNET, with the meaning of the OGC simple features (DE-9IM):
  - **Touches**: the boundaries meet, the interiors don't, e.g. the parcels next to a road parcel.
  - **Crosses**: a line runs through the other geometry, e.g. lines that cross a district boundary.
  - **Overlaps**: both have a part the other hasn't, of the same dimension, e.g. planning zones that overlap partly.
  - **Equals**: the same point set, whatever the order of the vertices or the start of a ring, e.g. features unchanged between two deliveries. Exact; a tolerance comes from *Snap to grid* in front (below).
  - **Covers** and **Covered by**: like Contains and Within, but a point on the boundary counts. A house connection that ends exactly on the parcel line is *covered by* the parcel, not *within* it.
- The candidates come from the spatial index of the overlay, as now. Every one of these relations needs the envelopes to meet, so the index loses nothing.
- A free DE-9IM pattern (e.g. `T*F**F***`) is not offered: the named relations are what users ask for, and a pattern nobody can read in a workflow is a support case.

### Unmatched features have their own output

- **Disjoint** is not a relation. As a join it gives every pair that doesn't meet, which is almost every pair: 1,000 × 1,000 features are a million items. What is wanted is the main features without any partner (an anti-join), e.g. connections that touch no main, or points outside every district.
- Join and Locate along line get *Unmatched* instead of *Keep unmatched*: **Keep** (in Main without overlay properties, as now), **Drop**, or **Output**: an output **Unmatched** of its own, like Valid and Invalid of Validate Geometry. The port shows only with Output (gview-pipe ADR 0043, as the Error output of Write Features).
- Spatial Join becomes version 2: the migration turns `keepUnmatched: true` into Keep and `false` into Drop, so stored workflows behave as before.

### k nearest

- Relation **Nearest** gets *Count* (k, default 1) besides *Max distance*. Each match is an item of its own (or a row of the set) with `<prefix>distance` and `<prefix>rank` (1 is the nearest). Equal distances keep the order of the overlay, so a run gives the same result every time. *First match only* doesn't apply to Nearest: *Count* says how many.
- The search uses the spatial index instead of comparing every pair. For a main point it is `SpatialIndex.Nearest(k)` with the exact distance to each geometry. For lines and polygons the index is searched in a box around the main geometry that doubles until k matches lie within the box's distance; that result is exact too. 10,000 × 10,000 features take seconds instead of minutes.
- Distances are in units of the srs. *Max distance* needs a projected srs, as now. Without it, Nearest also works in EPSG:4326, but `distance` is then in degrees, which the description of the property says.

### Snapping

- Spatial Join gets the operation **Snap**: the main geometries move onto the overlay geometries within *Tolerance* (needs a projected srs). *Snap to* picks how:
  - **Vertices** (default): vertices of the main feature within the tolerance move onto the overlay, and overlay vertices near a main segment are inserted into it, so neighbours share their boundary afterwards, e.g. parcels of a new survey onto the existing ones.
  - **Ends**: only the loose ends of lines, e.g. the connection lines onto the mains. *Ends* chooses **Nearest** (the end moves to the nearest point), **Extend** (the last segment is extended up to the target) or **Extend or nearest**.
  Each main feature snaps to the overlay geometries within the tolerance of its envelope, taken from the index. Properties stay. `<prefix>snapped` says whether the geometry moved, so an If can count the corrections.
- Spatial Aggregate gets **Snap together** for the features of one input, e.g. the parcels of one delivery among each other. The features are taken in input order, and each snaps to those before it as they are after their own snapping. The result depends only on the order, never on the run.
- Geometry gets **Snap to grid** (*Grid size*, e.g. 0.01 for centimetres): the coordinates are rounded to multiples of the grid size, and parts that collapse are removed as SpatialNET does. It prepares Equals and Compare Datasets (gview-pipe ADR 0050) for data that differs in the last digits. A polygon can become invalid this way; Validate Geometry behind tells.
- Snapping changes geometries but never adds or removes features, and it never moves the overlay. A result that becomes invalid stays in the output; checking it is the job of Validate Geometry, as with every other change of geometry.

### Noding

- Spatial Aggregate gets **Node lines**: each line is split where it crosses or touches another line of the input, one item per piece with the properties of its line and `part` (from 1, in the direction of the line). Lines that meet only at their ends stay whole. Afterwards a network has a node at every junction, as Network Trace and Line merge need. Polygons and points go through unchanged.
- *Tolerance* (Advanced, 0 by default) first snaps loose ends that stop short of another line (undershoots) onto it, as Snap with Ends and Nearest does. The line they reach is then split at that point.
- Self-crossings of a single line are not split. Collinear parts that two lines share stay twice, once in each line; removing duplicates is a job for Compare Datasets or Dissolve.
- It is built on `Cut`: each line is cut by the lines the index finds around it, the line itself excluded. All lines are in memory, as with Voronoi and Line merge; a record set is read completely first.
- Cutting lines by **another** input is Cut of Spatial Join, as now. It gets points too: lines of the main input are split at the overlay points that lie on them within *Tolerance*, e.g. mains at their valves, with `Substring` between the positions. Before that, it took only lines.

### For all

- The new operations work on items and record sets, and report progress like the other GIS nodes. The main input of Spatial Join is streamed. The overlay, and the whole input of Spatial Aggregate, is in memory, as now.
- Tolerances and distances are in units of the srs. Operations that need a tolerance need a projected srs, like Buffer.
- Each new relation and operation gets a description with an example (gview-pipe ADR 0043), examples in the examples files, tests on small geometries, and the GIS page of the gview-pipe docs (en and de).

## Considered options

- **A node Spatial Relate with one output per relation**: it shows several relations at once, but most workflows ask one question per step, and the matches would need the same properties and prefix as Join.
- **Disjoint as a relation**: it follows the OGC list literally, but gives the n × m pairs that nobody wants; the Unmatched output answers the actual question and stays linear.
- **A node Snapper of its own**: it would be clearer in FME's terms, but Snap needs the two inputs and the index of Spatial Join, and Snap together needs all features like the other operations of Spatial Aggregate.
- **Noding with SpatialNET's internal snap-rounding noder**: it is faster for whole networks and also nodes self-crossings, but it isn't public, and it would round every coordinate to a grid. If speed demands it, SpatialNET gets a public `Node` first and the operation switches to it.
- **NetTopologySuite** for relate, snapping and noding: excluded by ADR 0002; SpatialNET has all of it.

## Consequences

- Spatial Join version 2: *Unmatched* replaces *Keep unmatched* with a migration. Join and Locate along line get the output Unmatched with **Output**. Nearest gets *Count*, `distance` and `rank`, and the index replaces the comparison of all pairs. Cut also takes points.
- Spatial Join, Spatial Aggregate and Geometry get the operations Snap, Snap together, Node lines and Snap to grid. No new library and no new version of SpatialNET.
- The GIS page of the gview-pipe docs (en and de) gets the relations as a table with an example each, and the recipe for a network: Read Features (lines) → Spatial Aggregate (Node lines, *Tolerance* 0.05) → Validate Geometry → Write Features (Target File) or Network Trace.

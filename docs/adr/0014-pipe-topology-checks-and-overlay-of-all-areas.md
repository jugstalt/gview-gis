---
status: accepted
---

# Pipe: topology checks and the overlay of all areas

Validate Geometry (ADR 0009) checks each feature by itself: a self-intersecting parcel, a ring that isn't closed. The errors that cost the most in data maintenance lie *between* features: two parcels that overlap by a few square metres, a gap between two zoning areas, a main that stops 3 cm before the main it should meet, two cables that cross without a node, a line split into two pieces for no reason. Network Trace and the network builder of gView find some of them only after the build, as wrong results. FME answers this with the AreaOnAreaOverlayer (every piece where areas overlap or leave a gap becomes a polygon with the attributes of all areas above it), the AreaGapAndOverlapCleaner and checks of dangles and intersections; ArcGIS with topology rules. This is step 9 of the roadmap toward FME (step 8 is ADR 0013).

What exists:

- Spatial Join (ADR 0011) answers questions between two inputs: Within, Covered by, Touches, Crosses, Overlaps, Equals, with an *Unmatched* output. "Every valve lies on a main" and "every parcel lies in a municipality" are Spatial Join with *Covered by* and Unmatched **Output**.
- Spatial Aggregate has Polygonize, Node lines and Snap together, on all features of one input in memory; Dissolve has *Group by*.
- SpatialNET (ADR 0002) has `Polygonize` (nodes the lines on a grid and returns every bounded face; adjacent faces share their edge, the outer face is never returned), `UnionAll` for polygons and lines (lines are noded where they meet), the overlay operations, `PointOnSurface`, the DE-9IM predicates and a spatial index. No coverage functions, no public noder.

## Decisions

### Overlay of all areas

- Spatial Aggregate gets the operation **Overlay** (label *Overlay areas*): all polygons of the input are laid on top of each other, and every piece of the plane that a different set of polygons covers becomes one feature. Two zones that overlap give three pieces: zone A only, A and B, B only.
- How: the rings of all polygons go into one `Polygonize`, which nodes them on one grid and returns the faces. A point inside each face (`PointOnSurface`) finds, through a spatial index of the input polygons, the polygons that contain it. A face no polygon contains is an enclosed **gap**.
- Each piece gets `overlaps` (how many input polygons cover it) and `ids` (their item ids, in input order). *Properties* picks what else:
  - **List** (default): `sources`, an array of `{ id, properties }` of the polygons above it, as FME's list attribute; Set or Code take from it what they need.
  - **First**: the properties of the first polygon above it in input order, flat, e.g. when a priority order was sorted in front.
  - **None**: only `overlaps` and `ids`.
- *Gaps* (off by default): enclosed gaps come out too, with `overlaps` 0 and the ids of the polygons that border them in `ids`.
- Several layers are overlaid by merging them in front (Merge node), with a property that names the layer; the pieces then carry it in `sources`.
- *Group by* (as Dissolve) overlays each group by itself, e.g. per cadastral district. Lines and points of the input go nowhere: they are counted in a warning.
- *Grid size* (Advanced) is the grid of the noding, e.g. 0.001 for millimetres, so borders that differ in the last digits don't produce slivers; empty lets SpatialNET choose, as everywhere. Pieces are never dropped by size: a sliver is a real piece, and dropping it would leave a hole. Finding and handling slivers is a job for the topology check (below) or an If on `area` after Geometry Fields.
- All polygons of a group are in memory, like Polygonize and Snap together; a record set is read completely. *Max features* (Advanced, default 200,000 per group) fails before the overlay starts; larger data is overlaid per group. A tiled overlay in the manner of ADR 0007 waits until someone needs it.
- Point on area and line on area need no new operation: Spatial Join with Join/Within and Intersect already do them.

### Check Topology

- New node **Check Topology** (category GIS) checks the features of one input against each other. One parameter per rule, each off by default, so a workflow names the rules it relies on:

  | Rule | Geometry | Finds | Issue geometry |
  |---|---|---|---|
  | **Overlaps** | polygons | areas covered by more than one polygon | the overlap |
  | **Gaps** | polygons | enclosed areas covered by none | the gap |
  | **Dangles** | lines | line ends that touch no other line | the end point |
  | **Undershoots** | lines | dangles within *Tolerance* of another line, e.g. 3 cm short of the main | the line from the end to the nearest point |
  | **Overshoots** | lines | line ends that run less than *Tolerance* past the last line they meet | the overshooting piece |
  | **Missing nodes** | lines | lines that cross, or a line that ends on another one's interior, without a vertex there | the point |
  | **Overlapping lines** | lines | parts that two lines share | the shared part |
  | **Pseudo nodes** | lines | a point where exactly two line ends meet and nothing else, so the lines could be one | the point |
  | **Duplicates** | all | features with an equal geometry (exact, or within *Tolerance* after rounding to it) | the geometry |

- Overlaps and Gaps use the overlay above, so they share its grid and its numbers. *Min area* (Advanced) ignores smaller overlaps and gaps, e.g. 0.01 m² of rounding noise. Gaps are only enclosed areas: whether the polygons fill a municipality is Spatial Join *Difference* of the municipality and the dissolved polygons.
- Dangles, undershoots and overshoots consider only lines. *End points* (an optional second input, e.g. the house connections' buildings or the network's end devices) excuses dangles that end on one of its features: a cable that ends in a cabinet isn't a dangle.
- *Tolerance* is in units of the srs and needs a projected srs, as with Snap. Undershoots and Overshoots need it; the other rules use it only where the table says so.
- The rules run on the features as they are: Check Topology never changes geometry. Repair is Snap, Snap together, Node lines and Line merge (ADR 0011), Make valid of Geometry, or the overlay itself (an overlap piece goes to one of its polygons by an If and a Dissolve by id).

### Outputs

- **Valid**: features without an issue, as they came in.
- **Invalid**: features with at least one issue, with *Issues property* (default `topology_issues`), the list of the rules they break, e.g. `["Overlaps", "Dangles"]`.
- **Issues**: one item per issue, a feature with the issue geometry and `{ rule, ids, area or length }` (`ids`: the features involved, in input order), in the srs of the input. It is the error layer for a map, a report or the data inspector.
- An issue between two features is one issue, listed with both ids, not two. The order of the issues follows the input, so two runs on the same data give the same result.
- Like Validate Geometry the node routes and doesn't fail; *Max issues* (Advanced, default 100,000) stops a run on data that is broken through and through, with an error that says how many were found so far.

### For all

- Both work on items and record sets and report progress like the other GIS nodes. All features of a group, or of the input, are in memory, with the spatial index of SpatialNET.
- No new library and no new version of SpatialNET.
- Every rule and parameter gets a description with an example (gview-pipe ADR 0043), examples files, tests on small geometries (two squares that overlap by one cell, a ring with a hole, a T without a node, a line 3 cm short), and the GIS page of the gview-pipe docs (en and de) with a recipe: Read Features → Check Topology (Issues) → Write Features into an error layer, and Valid → Network Trace.

## Considered options

- **Rules in Validate Geometry**: one node for all checks would be simpler to find, but Validate Geometry streams feature by feature, and every rule here needs all features and an index. A second node keeps Validate Geometry cheap.
- **One node per rule** (as FME's transformers): clear in the canvas, but a check of a network needs five rules on the same lines, five indexes and five times the memory.
- **Topology rules between two layers** in Check Topology (must be covered by, must not overlap with): Spatial Join already has them with Covered by, Overlaps and Unmatched. A second way to say the same would drift apart.
- **Overlay through pairwise intersection** (Spatial Join Intersect of the input with itself): works for two zones, but n polygons that overlap give pieces that overlap again, and there is no gap. Polygonize of all rings gives each piece once.
- **Fixing in the check** (snap undershoots, cut overlaps away): convenient, but which polygon gets an overlap and which line moves is a decision of the data owner. The check finds; the repair nodes repair.
- **Using the validation rules of gView networks**: they check a built network (supply, connectivity), not geometry before the build; both are needed.

## Consequences

- Spatial Aggregate: the operation Overlay with *Properties*, *Gaps*, *Group by*, *Grid size* and *Max features*.
- New node Check Topology with the rules above, the optional input End points, the outputs Valid, Invalid and Issues.
- An internal overlay class in `gView.Pipe.Plugins.Gis` that both use; tests on small geometries; examples; docs in en and de.
- Large coverages (millions of parcels) are overlaid per group and checked per area (Read Features with a filter per district); until a tiled overlay exists, a check of a whole state's cadastre runs per district.

## Notes from the implementation

- An end is checked once, in this order: Overshoots, Undershoots, Dangles. An overshoot or undershoot is reported as such, not also as a dangle; with only Dangles on, it is a dangle.
- End points excuse within *Tolerance* (or exactly, without one), and they also explain a pseudo node.
- Missing nodes compare with the vertices of both lines (to 1e-7); a crossing at a vertex of both is a node. Overlapping lines are found on the same pass over the segments, one issue per pair of lines with the shared parts merged.
- Duplicates are one issue per group of equal geometries with all their ids.
- A hole that no other polygon fills is a gap, like any enclosed area.
- `ids` of an issue are the item ids; an item without one is named by its position from 1.
- Check Topology reads record sets completely and writes sets on its three outputs. The Overlay pieces carry the group values first.

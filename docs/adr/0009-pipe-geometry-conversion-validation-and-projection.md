---
status: accepted
---

# Pipe: geometry from and to fields, projection, validation and extraction

The GIS nodes of the Pipe plugin (ADR 0004) work on GeoJSON items and record sets (gview-pipe ADR 0049) that Read Features made. Data from elsewhere has no geometry yet: a CSV or Excel file with coordinate columns, a SQL table with a WKT column, an API that sends `lat`/`lon`. The other way round, a geometry has to go into a CSV, a mail or a database without spatial types. Items can be projected only while they are read or written, not after Geometry or Spatial Join. Make valid repairs geometries, but nothing says which ones are broken and why, although that is what a data check has to report. FME has the VertexCreator, GeometryExtractor and GeometryReplacer, Reprojector, GeometryValidator, CoordinateExtractor, Bounder and Tiler for these jobs. This is step 2 of the roadmap toward FME (gview-pipe ADR 0050 is step 1).

## Decisions

### Three nodes, sorted by what they do

- **Geometry** changes the geometry of each item and gets more operations: **Reproject**, **Bounding box**, **Vertices**, **Vertex count** and **Grid**.
- A new node **Geometry Fields** converts between geometry and plain fields. That is the way into GIS for CSV, Excel, SQL and JSON, and the way back out.
- A new node **Validate Geometry** sorts the items into the outputs **Valid** and **Invalid**, like If.

Everything in one Geometry node would grow to about 25 operations and need ports that depend on the operation. Converting and checking are separate steps of a workflow, and in FME they are separate transformers as well.

### Reproject (Geometry)

- *Target srs* (EPSG code, expressions allowed) projects the geometry and sets `srs` of the item. The source is the `srs` of the item, or *Source srs* (Advanced) for items that have none, e.g. from Geometry Fields without an srs. An item without either fails, because a guess would move it to the wrong place.
- Projection goes through gView (`GeometricTransformerFactory`, the same as Read Features), so the results are equal to what Read Features with a target srs gives.
- *Source grid* and *Target grid* (Advanced) choose a datum grid shift (a `.gsb` file in `PROJ_LIB`, e.g. for MGI to ETRS89). Empty takes the datum of the gView definition of the srs. The choice offers the files gView finds; without `PROJ_LIB` it is empty.
- On a record set the output set gets the new `srs`. A set whose features have mixed srs fails, as Read Features never makes one.

### More operations of Geometry

- **Bounding box**: the geometry becomes the rectangle around it, e.g. as a filter geometry for Read Features. A single point stays a point, and an extent without width or height becomes a line, because a polygon without area is invalid.
- **Vertices**: one item per vertex as a point, with `vertex` (from 1, over the whole geometry) and `part` (from 1, each ring of a polygon counts as a part) in properties that get *Property* as a prefix. Polygon rings leave out their closing point.
- **Vertex count**: writes the number of vertices into a property, like Area and Length; the geometry stays.
- **Grid**: the bounding box of the geometry is covered with cells of *Cell size*, rectangles or hexagons, one item per cell with `row` and `col` and the properties of the item. Rows and columns are counted from the origin of the srs and the cells are aligned to multiples of *Cell size*, so the grids of neighbouring items fit together and the same cell has the same row and col in every run. Hexagons have pointed tops; odd rows are shifted by half a cell. *Only intersecting cells* (on by default) keeps the cells that touch the geometry, so a district gives the cells over the district, not over its bounding box. *Max cells* (default 100,000) fails instead of filling the memory with a cell size that is too small. It needs a projected srs. One grid comes per input item; one grid over several items is a Spatial Aggregate (union all) in front.

### Geometry Fields

- **Point from X/Y**: *X field* and *Y field*, e.g. `lon`/`lat` or `rechtswert`/`hochwert`, and *Srs* (EPSG of the coordinates).
- **From WKT** and **From WKB** (hex or Base64, as SQL tools give it) from a *Field*. WKT and WKB are read with SpatialNET.IO, so every geometry type the GIS nodes know comes through. EWKT and EWKB with `SRID=` set the srs of the item; *Srs* applies when they don't.
- **To X/Y**, **To WKT** and **To WKB (hex)** write the geometry into fields. To X/Y needs points; for other geometries a Centroid or Point on surface comes first, which the error says.
- **Flat items become features**: an item without `properties`, as CSV, Excel or SQL give them, becomes `{ type: "Feature", properties: { …its fields }, geometry, srs }`. To X/Y, To WKT and To WKB go the other way if *Flatten* is on (default): the properties become the item, so Convert to File and SQL see plain columns. Items that are features stay features.
- *Remove source fields* (off by default) leaves out the X/Y, WKT or WKB fields after reading them. *Keep geometry* of the To operations (off by default) keeps the geometry beside the new fields.
- **Empty and broken values**: an empty X, Y, WKT or WKB gives a feature with geometry `null`; a CSV row without coordinates stays a row and is not dropped. Text that isn't a number or WKT fails the item by the error setting of the node, with the value and the row in the message. Numbers are read with a decimal point; a decimal comma is accepted when the text has no point, because Excel and CSV from German-speaking users often have one.
- On record sets the node reads flat records and writes features with the geometry as the binary field `geometry` of type `wkb`, and the other way round.

### Validate Geometry

- Output **Valid** gets the valid items and **Invalid** the others. Invalid items get *Reason property* (`invalid_reason` by default), e.g. `SelfIntersection at 512301.2 5401200.7; RingSelfTouch at …`, from the issues of SpatialNET `Validate()` with their location. With *Issue points* (off by default) every issue becomes one item of its own: a point at the location with the issue and the properties of the item, so the errors can be shown on a map or written into an error layer.
- The rules are those of SpatialNET (ADR 0002): rings oriented either way, no closing point needed. A missing geometry is invalid with *Require geometry* (on by default), with the reason `NoGeometry`.
- *Checks* (Advanced) can add stricter rules that SpatialNET doesn't count as errors: **Duplicate vertices** (two equal points in a row) and **Short segments** below a tolerance. Both are off by default.
- Validate Geometry only reports. Make valid stays an operation of Geometry, so a workflow can repair, check again and write what is still invalid into a log or mail.
- On record sets both outputs are sets.

### For all three

- They work on items and on record sets, and they report progress as the other GIS nodes do.
- Operations that measure in units of the srs (Grid, Short segments) need a projected srs, like Buffer.
- Z and M values are out of scope. SpatialNET works in 2D, and Point from X/Y has no *Z field*. Heights come with the raster step of the roadmap (height from a DEM).

## Considered options

- **All in the Geometry node**: one place to look, but about 25 operations in one dropdown, and Validate would need ports that come and go with the operation.
- **Reproject as a node of its own**: it changes the geometry like the other operations and has few parameters, so it is one more operation of Geometry.
- **Point from X/Y in gview-pipe without GIS**: possible as GeoJSON from two numbers, but it couldn't read WKT or WKB, project or validate. Geometry belongs to the plugin (roadmap decision: one geometry library, that of gView).
- **Projection with SpatialNET or proj4 directly**: would give different results from Read Features for the same srs. gView's transformer is the one the data sources use.
- **Grid as a node or in Spatial Aggregate**: Grid makes many items out of one, like Split parts and Vertices, so it is an operation of Geometry.

## Consequences

- A CSV of addresses with coordinates gets into a gView data source with Extract from File → Geometry Fields → Write Features; a check of a feature class is Read Features → Validate Geometry → Write Features into an error layer.
- The node reference, the GIS page of the gview-pipe docs (en and de) and the examples of the three nodes grow with them. The GIS page shows the chain CSV → Geometry Fields → Reproject → Validate Geometry → Write Features; it is no sample workflow of gview-pipe, because those run in its tests without the GIS plugin.
- Datum grids depend on the `.gsb` files of the installation. The plugin ships none; the docs say where they go.

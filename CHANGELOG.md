# Change Log

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](http://keepachangelog.com/)
and this project adheres to [Semantic Versioning](http://semver.org/).

## 9.26.4901

## Added

- Carto status bar: a slider for the opacity of the background map (0–100 %, for the session; it starts with the
  configured opacity and is kept when another map is opened).
- GeoJson Services query (GET): `parameters` with the values of the `@name` placeholders of `where`, as on POST
  (JSON object, e.g. `where=NAME=@name&parameters={"name":"Wien"}`); the values are written as SQL literals (quotes
  doubled, booleans 1/0, null). `where` stays a SQL where clause next to the CQL2 `filter` (not an alias of it);
  `parameters` without `where` or not a JSON object is a 400. OpenAPI lists the parameter; tests.
- gView.Pipe plugin: feature sets for millions of features ([ADR 0006](docs/adr/0006-feature-sets-in-pipe.md)).
  Read Features with Output *Feature set (read on demand)* gives one item that stands for the features; Spatial
  Aggregate, Geometry, Spatial Join and Write Features take it and read the features one by one (WKB, no GeoJSON),
  a set in gives a set out in the binary store of the run. New node *Feature Set*: Cache (memory or temp folder),
  To items, From items. Dissolve over a set unites in blocks per group, sorted by the data source where possible;
  Write Features answers a set with `{ written, failed }` and a set of the failed features, and reads a set of the
  same data source into the temp folder first. 250,000 polygons Read → Dissolve → Write: 33 s and 160 MB instead of
  195 s and 6.3 GB, one million 93 s and 220 MB; needs gView.Pipe.Abstraction with `IPipeBinaryStore.CreateAsync` (gview-pipe ADR 0047); tests
  and `FeatureSetBenchmark`.
- gView.Pipe plugin: the feature sets are record sets of gView.Pipe now (gview-pipe ADR 0049, [ADR 0006](docs/adr/0006-feature-sets-in-pipe.md)),
  so Filter, If, Switch, Set and Limit take millions of features as well, feature by feature, and `$set` names the set
  in expressions. A feature is the record `{ type: "Feature", id, properties, srs }` with its geometry as binary field
  `geometry` of type `wkb`; the plugin registers the WKB converter (GeoJSON for expressions and items, WKT as text,
  `bbox` of the set) and the source `gis` of the sets read on demand, which Pipe signs, so a set item made up of other
  data never runs a query. Read Features: Output *Record set* (read now into the temp folder of the run) and *Record
  set (read on demand)*; stored workflows with *Feature set* migrate to the latter (node version 2). The GIS nodes
  also read sets of other sources, e.g. the SQL node, with the fields as properties. The *Feature Set* node is
  obsolete and hidden: stored workflows keep running, new ones use *Record Set* of gView.Pipe. Needs
  gView.Pipe.Abstraction 0.1.1; the internal `GPFS` file is gone.
- gView.Pipe plugin: dissolve of millions of polygons ([ADR 0007](docs/adr/0007-dissolve-of-millions.md)): per group
  in Morton order, in blocks of 1,000 on all processors (*Threads*, Advanced) and then 16 results at a time, with one
  grid, so borders shared by neighbours cancel in SpatialNET before the overlay. The land use of a cadastre (3.1
  million polygons, 26 groups) in 14 minutes instead of more than four hours; needs SpatialNET 0.10.0-preview.10.
- gView.Pipe plugin: converting, projecting and checking geometries ([ADR 0009](docs/adr/0009-pipe-geometry-conversion-validation-and-projection.md)).
  New node *Geometry Fields*: Point from X/Y (decimal comma accepted), From WKT and From WKB (hex or Base64; EWKT
  and EWKB set the srs), To X/Y, To WKT and To WKB (hex), flat rows to features and back. New node *Validate
  Geometry*: outputs Valid and Invalid with the reason (`SelfIntersection at x y`), optionally one point per issue,
  missing geometries, duplicate vertices and short segments. Geometry node: *Reproject* through gView with the srs of
  the item (*Source srs* for items without one) and optional datum grid shifts (`.gsb` in `PROJ_LIB`), *Bounding
  box*, *Vertices*, *Vertex count* and *Grid* (rectangles or hexagons, row and col from the origin of the srs, *Max
  cells*). All on items and record sets; examples and tests.
- gView.Pipe plugin: files as data sources ([ADR 0010](docs/adr/0010-pipe-files-as-data-sources.md)). Read
  Features and Copy Feature Class read with *Source* File the attachment of each input item (GeoPackage, gView FDB,
  a ZIP with shape files, GeoJSON, GML with its `.xsd`); Write Features and Copy Feature Class write with *Target*
  File a new file attached as `data` (GeoPackage, FDB, shape files or GML as ZIP). Write guesses the schema of the
  new file from the first 1,000 features (or takes *Schema*); the format comes from the extension or *Format*. The
  files live in `<temp>/gview-pipe-gis/<execution>/<guid>` while the node runs; ZIPs are unpacked only there,
  without `..` entries, within 4 GB and 10,000 entries. The gView Datasource credential gets the types GeoJSON and
  GML. Write Features and Copy flush file databases (GML) after writing. Examples and tests.
- gView.Pipe plugin: spatial relations, k nearest, snapping and noding ([ADR 0011](docs/adr/0011-pipe-spatial-relations-snapping-and-noding.md)).
  Spatial Join (version 2) joins also by *Touches*, *Crosses*, *Overlaps*, *Equals*, *Covers* and *Covered by*;
  *Unmatched* (Keep, Drop, Output with a port Unmatched) replaces *Keep unmatched*, migrated. *Nearest* gets *Count*
  with `<prefix>distance` and `<prefix>rank` and searches the spatial index. New operation *Snap* (Vertices or Ends,
  *Tolerance*, `<prefix>snapped`); *Cut* also splits lines at overlay points. Spatial Aggregate: *Node lines* (split
  at crossings and junctions, `part`, *Tolerance* closes undershoots) and *Snap together* (in input order). Geometry:
  *Snap to grid*. On items and record sets; examples and tests.
- gView.Pipe plugin: projection for the map of the data inspector (gview-pipe ADR 0052). `GisGeometryPreview`
  implements `IPipeGeometryPreview` with the projections of gView (as Reproject), one transformer per srs; unknown
  codes and broken geometries give null. Built against gView.Pipe.Abstraction 0.1.2 (`GViewPipeAbstractionVersion`).
- KML, DXF and a streaming GML with a WFS 2.0 client ([ADR 0012](docs/adr/0012-kml-dxf-and-a-streaming-gml-with-wfs-client.md)).
  New projects `gView.DataSources.Files` (file datasets: scan once, read on demand, where clause through CQL2, new files
  insert only), `gView.DataSources.Gml` (GML 2.1/3.1/3.2 streamed, several types per file, schema optional; written as
  GML 3.2 with its schema; the WFS client: 2.0 first, then 1.1/1.0, paging with count/startIndex, BBOX and where
  clause as FES filter, Basic auth or a header), `gView.DataSources.Kml` (KML/KMZ as `points`, `lines`, `polygons`
  with name, description, folder and extended data; written as KML 2.2 with a schema) and `gView.DataSources.Dxf`
  (ASCII DXF from R12: points, lines, polygons, texts and inserts with layer, color, linetype and handle, arcs and
  bulges densified; written as R2000). The GML dataset and database keep their plugin GUIDs; the WMS dataset (types
  WFS and WMS_WFS) uses the new client; the old GML dataset and WFS client are removed. DataExplorer: GML, KML/KMZ and
  DXF files with their feature classes, instead of the OGR objects for KML and DXF. gView.Pipe plugin: credential types
  WFS, KML and DXF, file formats KML/KMZ and DXF for Read, Write and Copy, GML without its schema, *File SRS*
  (Advanced) for files without one; tests in `gView.DataSources.Files.Tests`.
- gView.Pipe plugin: topology checks and the overlay of all areas ([ADR 0014](docs/adr/0014-pipe-topology-checks-and-overlay-of-all-areas.md)).
  Spatial Aggregate gets *Overlay areas*: all polygons on top of each other, one feature per piece covered by a
  different set of them, with `overlaps`, `ids` and *Properties* List (`sources`), First or None; *Gaps* adds the
  enclosed areas covered by none, *Group by* overlays per group, *Grid size* and *Max features* (200,000) are
  Advanced. New node *Check Topology* with the rules Overlaps, Gaps, Dangles, Undershoots, Overshoots, Missing nodes,
  Overlapping lines, Pseudo nodes and Duplicates, the optional input End points (excuses dangles and pseudo nodes),
  and the outputs Valid, Invalid (`topology_issues`) and Issues (one feature per issue with `rule`, `ids`, `area` or
  `length`); it never changes geometry. Items and record sets; tests on small geometries.
- gView.Pipe plugin: raster values and heights ([ADR 0015](docs/adr/0015-pipe-raster-values-and-heights.md)).
  Credential type *Raster*: a file, a folder of tiles (*Pattern*, subfolders included; the headers are indexed in
  memory and read again when a file changes; tiles with another srs or cell size are left out with a warning) or the
  URL of a Cloud Optimized GeoTIFF, with *Srs*, *Band* and *No data*. New node *Raster Value* with *Source* Credential
  or File: *Value at point* (a multipoint gets an array, lines and polygons their point on surface), *Line profile*
  (every *Step* and at the vertices: min, max, mean, start, end, ascent, descent; *Profile* Array or one point item per
  sample) and *Zonal statistics* (cells whose centre lies inside: count, min, max, mean, sum, nodata, *Classes* with
  count and share; *Max cells* fails before reading); *Interpolation* Bilinear or Nearest; no data and points outside
  give null. Items and record sets, read through `gView.DataSources.RasterNet`; tests with ASCII grids.
- Render Map and Seed Tile Cache through gView Server ([ADR 0013](docs/adr/0013-pipe-render-map-and-seed-tile-cache-over-http.md)).
  gView.Pipe plugin: credential type *gView Server* (URL, client id and secret, timeout) and the nodes *Render Map*
  (a map per item, around all items or of a fixed box, as PNG, JPEG or a one-page PDF with a title; the items
  highlighted as geometries or by object id, a filter per layer) and *Seed Tile Cache* (render missing, refresh or
  only drop the tiles that the items, a box or the whole cache touch, per scale, in compact bundles or explicit
  tiles; *Max tiles* fails before the first request). New `GViewServerClient` in `gView.Server.Clients` (token of
  the GeoJSON service, renewed before it expires, one retry after a 401). Server: `GetMapRequest.HighlightFeatures`
  (GeoJSON in the CRS of the request, drawn on top; at most 1,000 features and 100,000 vertices, else 413), the
  tile service command `invalidate/{compact|explicit}/{ul|ll}/{epsg}/{scale}/{rows}/{cols}.{format}` with ranges
  (deletes explicit tiles or whole compact bundles, keeps bundles being rendered as busy) and the access type
  *TileCache* (32) for services and folders, which `invalidate` needs, also refused for anonymous users.
  `gView.Cmd.RenderTileCache`: `-action render|refresh|invalidate`; fixed: a bbox inside the cache extent was refused.
- gView.Pipe plugin, Geometry node: *Split parts* (one item per part of a multipart geometry, with its holes and the
  properties; *Min area* drops slivers, *Property* numbers the parts) and *Remove holes* (fills holes smaller than
  *Min area*), for items and feature sets, e.g. the single forests of a dissolve for rendering at every scale; tests.
- gView.Pipe plugin: spatial index of gView FDB feature classes (ADR 0008). Feature Class and Copy Feature Class
  define it on create (*Index bounds*, *Index levels*; else the index of an FDB source, the extent of the source or
  the dataset default), Write Features and Copy keep it after writing (*Spatial index*: Auto, Always, Never), and
  Feature Class has the operation *Rebuild spatial index*. Before, the nodes created feature classes without index.
- FDB: `IFDBSpatialIndexMaintenance` (index info, apply, rebuild with progress, extend extent, levels from the count)
  for all storages, used by `FDB.CreateFeatureClass` too, which no longer writes a BinaryTree2 definition over the
  R-Tree of SpatiaLite and GeoPackage storage.
- gView.Pipe plugin: progress of the feature set nodes, on the node in the editor (gview-pipe ADR 0048) and in the
  log every 10 seconds and at every step: count, share of the total (counted by the data source meanwhile), rate,
  groups and what the node does, e.g. waiting for the data source to sort.

## Changed

- WMS over GeoServices: the links of the service page and the capabilities use the Esri spelling
  `.../MapServer/WMSServer` (the route was and is case insensitive); WMS 1.1.1 and 1.3.0 both work there.
- Network refresh metadata (Carto, `gView.Cmd network refresh`): faulty validation rules (unknown types in their
  patterns, unknown tiers) are warnings like on build and are written into `network.json`; before, the refresh
  stopped on them, so rules could not be edited without a rebuild. Validate still fails until they are fixed.
- WFS: the request log names the GetFeature type names, the kind of filter (the BBOX itself, `filter`,
  `resourceId=n` or the stored query) and the number of features written (`hits=` for `resultType=hits`).
- Server UI: the service page shows the description of the service map (map settings in Carto) below the header,
  if the map has one.

## Fixed

- gView.Pipe plugin: Reproject of a multipoint failed ("Element count … does not fit"): gView writes the points of a
  multipoint into WKB without their own header; the plugin writes them as standard WKB now.
- Carto status bar: the tile scale menu (the triangle next to "Tile 1:…") did not open; with MudBlazor 9 the custom
  activator opens it itself now. An open menu also shrank with every mouse move over the map (the status bar renders
  for the coordinates and repositioned it); the menu is a component of its own (`TileScaleMenu`) that only renders
  when the tile level changes, with a fixed maximum height.
- Carto snap to tile scales: moving the map snapped it to another tile scale. A background map with fixed zoom levels
  (e.g. GK-M34) can't reach every tile scale exactly (1:1 000 became 1:1 732), so the next pan saw "no tile scale" and
  jumped to 1:2 500, also again on that level. Snapping now only follows a zoom: a scale that did not change (within
  1 %) is a pan and is never snapped (`MapTileScales.SnapScale`); tests.
- Carto zoom to a scale (tile scale menu, snap, scale dialog, switching snap on): the map landed beside the scale
  (1:5 000 → 1:3 480, 1:1 000 → 1:696 with a GK-M34 background), because the zoom fitted an envelope into the
  background CRS. The zoom is now computed from the scale of the current view (`LMap.ZoomByScaleFactor`, the center
  stays); with a background of fixed resolutions the nearest of its levels is taken, so tile scales that are levels
  of the background are hit exactly. Snapping and this zoom also used the scale of the map's own display, which with
  another map CRS (a Web Mercator map over the GK-M34 background) is off by the projection (1:25 000 read as about
  1:36 700, so zooming out snapped one level too far); they now use the scale as it is drawn and shown in the status
  bar (`MapRenderService.ViewScale`, in the CRS of the map control).
- WMS 1.1.1: GetCapabilities was sent as `text/plain`; it is now `application/vnd.ogc.wms_xml` (`/ogc` and
  GeoServices `.../MapServer/WMSServer`).
- WFS: `Transaction`, `LockFeature`, `GetFeatureWithLock` and `GetGmlObject` were answered with the stored query
  list (HTTP 200) instead of `OperationNotSupported` (501), the WFS is read only. `WFSRequest.IsNotSupported` now
  decides it for every version before the operation runs (also `GetPropertyValue`, `CreateStoredQuery`,
  `DropStoredQuery`; `ListStoredQueries`/`DescribeStoredQueries` only in 2.0.0); tests.
- GeoJson Services `.../applyEdits`: a database without edit sessions (no transaction) ran adds, updates and deletes
  of a layer one after another, so a failing later step left the earlier ones applied (not all or nothing). Without
  an edit session a request may now hold only one step (adds, updates or one delete), otherwise it is rejected.
- GeoJson Services `.../identify`: with `layerOption=all` the `layers` ids were ignored and every layer was queried.
  The ids (also `+id`/`-id`) now pick the layers like GetMap, all layers regardless of visibility stay the default.
- GeoJson Services `.../find`: names in `searchFields` that are no text field of the searched layers were silently
  dropped; they are now a 400 like unknown `outFields`/`orderBy`.
- Renderers "query only features of these classes" (Value Map, Quantity): the value field was written unquoted into
  the where clause, so a mixed case name on PostgreSQL/PostGIS (folded to lower case) or a name with blanks or other
  characters made the where clause invalid and the layer drew nothing. The field is now quoted for the SQL dialect of
  the source (PostgreSQL/SQLite `"…"`, SQL Server `[…]`); without a known dialect such a name gets no restriction
  (the layer draws as without the option); tests.
- Carto: private copies of symbols and renderers were never released (`Release()`): the originals of the symbol
  scale bar (group renderer list and quick symbol editor) after Apply, after pasting a renderer or when the bar was
  closed without Apply/Cancel, the revert copy of the group renderer item editor, and the previous renderer of the
  renderer clipboard. Cancel hands the originals back into the renderer instead of cloning them again, and closing
  the scale bar awaits its Cancel (errors are shown instead of lost).

## 9.26.4306

## Added

- gView.Pipe plugin `gView.Pipe.Plugins.Gis` ([ADR 0004](docs/adr/0004-gview-as-pipe-plugin.md)):
  nodes for the workflow app gView.Pipe that work with the gView data sources. gView.Pipe loads
  it from a gView app folder (`Pipe:ExternalPlugins`).
  - Credential type gView Datasource: PostGIS, SQL Server geometry, SDE, shape files,
    GeoPackage, gView FDB or any dataset plugin GUID; `Allow schema changes` switch.
  - Read Features: features as GeoJSON items, with where clause, match field, spatial filter
    (a GeoJSON geometry or a bounding box), field list, order by, offset, limit and target SRS;
    output as features, distinct values or a count. The feature class is a choice list of the
    data source.
  - Write Features: insert, update, upsert and delete by object id or a key field; geometries
    are projected into the feature class. Write fields and write geometry limit what is
    written (e.g. only one field of an update), field mapping renames properties, unknown
    properties are ignored or an error, and with `On error` = skip item the items that can't be
    written go to an Error output. Mode Update where sets fixed values on all features of a where
    clause without items, e.g. a default colour before the computed ones.
  - Feature Class: list, describe, create (from a described schema, with additional and
    excluded fields), create if not exists, truncate and delete feature classes.
  - Copy Feature Class: copies a feature class with its schema and features inside gView, from
    one data source to the same or another (create, append, replace; where and spatial filter),
    for volumes too large for items.
  - Geometry, Spatial Aggregate and Spatial Join: buffer, centroid, hulls, simplify, make valid,
    densify, area/length; dissolve with group by and aggregates, union, Voronoi, Delaunay, line
    merge, polygonize; intersect, clip, difference, cut and spatial join (intersects, within,
    contains, nearest); offset curve, smooth, point at distance; locate points along lines;
    Voronoi cells cut to a clip geometry. They work on the GeoJSON items with SpatialNET only,
    without a data source.
  - Network Trace and the credential type gView Network (the folder of a network built with
    gView): Feeders labels every line with the source and branch it hangs on (e.g. transformer
    and connector) in one run, Multiple for lines reached from more than one branch; Trace runs
    once per input item. One item per line feature without geometry, object id as `id`.
    Output fields (source and branch id, all ids as text, kind, classes as object id modulo Classes, Multiple and
    Open class) and Open lines (switched off lines at a separation point, kind Open).
  - Deploy build: the plugin is part of the server and web apps ZIPs and Docker images.
- Network searches: new operation `feeders` (gView.Cmd `-u feeders -branches …`, server REST
  `networkserver/feeders?branches=…`): every edge gets its source, its branch (the first edge
  at the source, e.g. the connector) and its cost from the source; `openEdges` / `-open-edges`
  adds the edges no branch went along at reached nodes as Open.
- PlugInManager: `PluginDirectory` sets the folder scanned for plugins (default: folder of the
  entry assembly); inside an isolated load context plugins are loaded into that context.
  `gView.Pipe.*.dll` are never scanned.
- Vector tile cache (Mapbox Vector Tiles, MVT 2.1) for the grid of the tile service metadata
  ([ADR 0003](docs/adr/0003-vector-tile-cache.md)): any EPSG code and the metadata scales, not
  only WebMercator. New metadata options `supportMvt`, `mvtLayerAttributes` (extra fields per
  layer, `*` for all) and `mvtSizeWarningKb`.
  - Tiles: one gzipped `.pbf` per tile with one MVT layer per map layer, clipped, simplified
    and quantized per scale with SpatialNET.IO; the OID becomes the feature id, raster layers
    are skipped.
  - Seeding: `RenderTileCacheCommand` / DataExplorer "Render Tile Cache" with image format
    `pbf`, exploded and compact (`.pbfbundle`).
  - Serving: `vtc/[{folder}/]{name}/{exploded|compact}/{ul|ll}/{epsg}/{level}/{row}/{col}.pbf`,
    rendered on the fly and cached if the metadata allows it, and
    `vtc/[{folder}/]{name}/{z}/{x}/{y}.pbf` for Mapbox conform WebMercator caches.
  - Styling: `vtc/[{folder}/]{name}/style.json` (MapLibre/Mapbox GL style v8 derived from the
    Simple, ValueMap, ManyValueMap, Quantity, ScaleDependent and FeatureGroup renderers, sizes
    following the reference scale) and `tilejson.json`, both with the tile grid as `gview:grid`.
  - Labels: Simple, Advanced and ScaleDependent label renderers become GL `symbol` layers. The
    label text is computed by gView (field, expression, script) and stored in an extra MVT layer
    `{layer}__labels`, on one label point per feature (polygons, points) or along the line.
    Font family and style, size (reference scale), color, halo (glowing text), alignment and
    offset are taken over; blockout labels are approximated by a halo.
    Large polygons are labelled in every tile their part covers to at least
    `mvtLabelTileCoverage` (metadata, per layer `mvtLayerLabelTileCoverage`; default 0 =
    one label per polygon).
  - Sprites: `vtc/[{folder}/]{name}/sprite.json|png` and `sprite@2x.json|png`, rendered by gView
    from the renderers' symbols. Picture, svg, font and non-circle markers become `icon-image`
    (scaled per zoom with the reference scale), hatches and other fills become `fill-pattern`.
  - WMTS: the capabilities list a layer `{service} EPSG:{epsg} vector` per EPSG code with the
    format `application/vnd.mapbox-vector-tile` and a RESTful template on the `vtc` route
    (all levels, no seeded cache needed).
  - Glyphs for MapLibre/Mapbox clients: `vtc-glyphs/{fontstack}/{start}-{end}.pbf` (signed
    distance fields rendered from the installed fonts with gView's graphics engine, cached in
    `{TileCachePath}/_glyphs`); styles with labels refer to it as `glyphs`.
  - Leaflet clients: the separate project
    [leaflet-gl-vectortiles](https://github.com/jugstalt/leaflet-gl-vectortiles) draws gView vector
    tiles of any grid into Leaflet maps of the same projection (e.g. Proj4Leaflet maps in GK M34).
  - Test viewer for OpenLayers: `src/Playgrounds/VectorTilesViewer/index.html`.
- Networks (SpatialNET): utility and street networks built from the point and line layers of a map,
  searched in gView.Cmd, Carto and gView Server (new project `gView.Framework.NetworkModel`).
  - Config: `NetworkConfig` (JSON) with the node and edge layers, type facets (e.g. Ebene,
    Objektart, Bauart; values from fields or templates), weights, tolerance, shard polygons and
    the network directory (default `{map}.network` next to the mxl). Kept in the map as
    `NetworkModule`; Carto edits it on the module page (tabs General, Layers, Rules, Build, JSON
    import/export, pattern pickers per facet) and on a Network page in the layer settings.
  - Build: gView.Cmd `Network -u build` (or `-u config-from-mxl` for a config from a map), from
    the Carto module page and the search tool (status and live log), and from the server admin
    page (background job per service, status, reports). One binary file per shard plus
    `nodes.idx` and `network.json`, written into `{dir}.building` and swapped in atomically.
    Duplicate points of one layer are left out; points of different layers at one place stop the
    build (`NodeConflicts = Error`) or are merged by TOC priority (`PriorityByToc`, the others
    become aliases, `aliases.idx`, `merged.json`). Node and edge ids follow from the features and
    stay the same between builds.
  - Searches (`NetworkQueryService`, shared by all three): `trace`, `reach`, `path`, `supply`,
    `info` and `validate`, with type filters, blocked nodes, weights and a maximum cost. Nodes are
    given as `Layer#OID`, id or type pattern (e.g. `[*,Trafo,*]`); merged points stand for their
    node. Results as CSV or GeoJSON with the real parts of the line features (measures).
    `FileNetworkGraph` loads shards on demand and keeps them in an LRU cache;
    `NetworkGraphCache` opens the network again after a rebuild.
  - Rules: neighbour count rules in the config (and `network.json`), checked by
    `validate` with a summary per rule and the violations (also of merged points); never at build.
  - gView Server: NetworkServer as its own resource
    `geoservices/rest/services/[{folder}/]{id}/networkserver` and `/{op}` (HTML forms without
    parameters), listed as service type when the network is built and the user has the new right
    `network`, linked from the MapServer page. Parameters as in the CLI plus `outSR`, `geometry`
    and `attributes=true` (fields of the original features, `outFields`, needs the right `query`).
    Networks live in `{services-folder}/networks/{folder}/{service}.network` and are removed
    with the service. Limits in appsettings `Network`: `MaxResultNodes` (50000), `TimeoutSeconds`
    (120), `MaxParallel` (2), `MaxLoadedShards` (512), `IdleMinutes` (30).
  - Carto: "Network Search" tool: click a node, choose the search, the result is drawn with the
    real line parts and can become the selection or a GeoJSON file in `{network}/results`;
    validate uses the rules of the map without a rebuild and lists the violations (click zooms),
    the report is a side panel.
- Networks: line ends that only arise when the network is built (helper nodes, e.g. where a
  Leitung hangs on an Anlagen Verbinder at a station) can be picked and used as start nodes, and a
  branch can be switched off to see which customers lose their supply.
  - Build: the network directory gets `spatial.idx` (every node, line end and merged point at its
    location) and `edges.idx` (every edge id); networks built before have to be built again.
  - References: `@x,y[~radius]` means the nearest node (also a line end, default radius 10 x the
    build tolerance), edges are given as `Layer#OID` (every part of the line), `Layer#OID/part`
    or id. Line ends are labelled with their lines, e.g. `end of Verbinder#12, Leitung#3456`.
  - Type patterns can be negated with a leading `!`, e.g. the filter `![*,Anlagen Verbinder,*]`
    keeps a trace from a line end on its branch instead of running back over the station.
  - Searches (`NetworkQueryService`, gView.Cmd, NetworkServer, Carto): `disable` switches edges off
    for one search; new operation `outage` switches edges off and reports the affected customers
    (supplied before, not after; only the connected part of the network is computed, found
    without the directions of the edges so a box finds its station also in networks with
    directed lines, while the supply itself follows the directions), the
    customers still supplied through a mesh and the dead edges; new operation `nearest` lists the
    nodes nearest to `x`/`y`. Supply and outage default to the new network config settings
    `supplySources` and `customers` (Carto: network module, tab General, card "Supply").
  - NetworkServer: `inSR` for `x`/`y` and the `@x,y` references, `snap=true` sets the line ends
    of the result exactly onto the nodes (a valid network for power flow software; a shift over
    the build tolerance is reported), forms for `outage` and `nearest`; edges have a `kind` and
    GeoJSON edges `from_node`/`to_node`.
  - Carto network search: a click picks the nearest node of the network (real node, line end or
    merged point) instead of only the points of the node layers; outage picks the line part
    under the click, draws the switched off edge red and the dead edges orange; GeoJSON export
    can snap the line ends onto the nodes. Ctrl-click adds a pick or removes it again: several
    edges to switch off (outage), several starts (trace, reach), sources and sinks (supply).
    Map clicks in Carto now carry the Ctrl key (`MapClickEventArgs.CtrlKey`); a Ctrl-click without
    dragging is a click again (the Ctrl box of the Leaflet map swallowed it), Ctrl-drag still draws a box.
    The pin buttons show how many are picked ("1 edge", "3 nodes"); the report lists the picked items
    (label and reference, ✕ removes one, ⌖ zooms to it, also to typed `Layer#OID` and `@x,y`) with a
    copy button for the references, opens after Run and copies the result (text plus the nodes tab
    separated, e.g. for Excel; validate only the text). Networks are built only from the network module
    page; the Build button of the tool is gone. A running search can be cancelled (Run becomes Cancel)
    and shows where it stands (e.g. `trace: 28,672 node(s) found`, `supply: 120/840 source(s)`).
  - Searches (`NetworkQueryService.Run`) report their progress and stop on cancellation, also on the
    server when its timeout is reached (before, a search kept running in the background); gView.Cmd
    prints the progress lines.
- Carto: the map zooms deeper than the resolutions of the coordinate system, down to the setting
  `MapControl:MaxScale` (default 1:10); the resolutions beyond the last one are extrapolated and
  background tiles are upscaled beyond their native zoom.
- Carto: when the window gets narrow, the ribbon boxes collapse into menu buttons (File first, then
  Map) instead of wrapping out of sight.
- Carto: "Clear Selection" tool for the whole map and for the selected layer.
- Carto: the Value Map, Many Value Map and Quantity renderers change all class symbols at once
  (menu `More ...`, the Quantity renderer now has one too, `Remove All` moved into it):
  - `Recolor ...`: new colours in list order from a palette (Viridis, Blues, Greens, Reds,
    YlOrRd, RdYlGn, RdBu, Set1, Set3, Paired), a gradient between two colours or random; reverse,
    fill and/or outline for polygons, the transparency of each symbol is kept.
  - `Set Symbol Properties ...`: sets checked properties (colour, width, dash style, fill
    opacity, size, smoothing) to the same value for all classes.
  - "All other values" is left out unless included; classes with composite symbols are skipped.
- Carto: classes of these renderers can be selected (checkbox, Shift for a range, All / None /
  Invert, Remove selected); Recolor, Set Symbol Properties and paste then work on the selection
  only.
- Carto: copy and paste of symbols: Copy / Paste buttons next to Random and Undo wherever a symbol
  is edited (also across layers of the same geometry type), `Paste Symbol` and `Paste Symbol, keep
  colors` in the `More ...` menu of the class renderers and `Apply to ...` in the symbol card of a
  class. "Keep colors" takes the style from the pasted symbol and keeps the colour of each class.
- Carto: number of features per class in the class renderers (counted by `Add All Values` in one
  grouped query, or with `More ...` > `Count Features`; respects the layer filter); classes without
  features are greyed out, `Select empty` selects them, `Order by ...` sorts by label, value or count.
- Carto: Quantity renderer wizard: methods Equal Interval, Quantile and Natural Breaks (Jenks), colours
  from a palette (style of the minimum symbol) or interpolated between the minimum and maximum symbol,
  decimals for limits and labels (`10 – 20` instead of `0.30000000000000004 - 0.4`); minimum, maximum
  and classes respect the layer filter, feature counts are shown after creating.
- Carto: the symbol of a class is edited in a panel that opens below the class (click on the symbol,
  click again or ✕ to close) instead of a card that replaced the list; the list keeps its scroll
  position.
- Carto: `Undo` above the class list of these renderers takes back the last changes to the classes
  (up to 20 steps: add all values, remove, delete, move, recolor, set properties, paste, apply to,
  order by, label style, data value => label, quantity wizard); it starts over when the field changes.
- Carto: Layer Settings → Source has a Statistics card with a `Count` button: number of features in
  the class and, if the layer has a filter, also with the layer filter. Counts only on click (database
  `COUNT` where supported, otherwise all features are read, e.g. WFS or GeoServices). Errors are shown
  as a short message; if only the layer filter is broken, the class count stays visible
  (`5 in class, layer filter failed: ...`).
- Carto: maps for tile caches with fixed scales. Map Settings → Tile Scales holds the scales the map
  is designed for (presets 1:1.000.000 … 1:1.000 and Web Mercator zoom 0–21, stored in the map
  document, independent of the tile cache metadata of a published service). In the layer settings
  (Feature and Label Renderer) a card Tile Scales converts the current renderer of any type into a
  Scale Dependent (Label) Renderer with one copy per tile scale the layer is visible at, instead of
  starting over with an empty one. Each level is drawn up to the geometric mean of its neighbour
  levels (1:1.000 / 1:2.500 → 1:1.581), so there are no gaps, overlaps or rounding issues at the tile
  scale. On a scale dependent renderer the card syncs it with changed tile scales: items keep their
  renderer and get the new range, missing levels get a copy of the nearest level, items that fit no
  tile scale stay unchanged. A preview shows every change before it is applied. Items remember their
  tile scale (`TileScale`, optional in the map document) and are listed as `1:1.000 (… – 1:1.581)`.
- Carto: with Tile Scales the status bar shows the tile level of the current map scale (`Tile 1:1.000`,
  the level whose renderers are drawn); a click lists the tile scales and zooms to one. `Snap` (status
  bar or Map Settings → Tile Scales, stored in the map document) snaps the map to the tile scales after
  zooming: zooming out goes to the next smaller tile scale, zooming in to the next larger one, beyond the
  outermost levels the map zooms freely.
- Carto: Map → `Tile Scale Renderers` (only with Tile Scales) converts or syncs the feature and label
  renderers of many layers at once. The dialog lists every layer with what would happen (`convert: 5
  levels`, `sync: 2 new, 3 adjusted`, `up to date`, `not visible at any tile scale`); feature and label
  renderers can be switched off, layers selected (All / None / With changes). Preselected are the layers
  of the selected TOC group, the selected layer or all layers. A restore point is set before.
- Carto: scale a symbol in percent: line widths, point sizes, offsets and font sizes, also all parts of
  symbol collections. A small bar with a percent field and -/+ (5 % steps) previews the scale live,
  always from the original symbol, until `Apply`; closing the bar restores the original. It works like
  drawing at a reference scale (same min/max limits and the 1 px minimum, a hint shows how many values
  are at a limit); widths in map units are multiplied directly; values are rounded to 0.1. Available
  everywhere symbols are edited quickly (legend in the TOC, renderer pages, class lists) and with Undo.
- Carto: the item list of the Scale Dependent / Group renderers shows the symbols of each item. A click on
  a single symbol opens the symbol editor below the item, items with more symbols (eg. Value Map) show the
  first three and `+n` and open the renderer. Each item can scale all its symbols at once; only one
  scale bar is open at a time, below its item.
- Carto: the items of the Scale Dependent / Scale Dependent Label / Group renderers are edited live: changes
  to an item's renderer or properties go into the group at once, `Done` is gone and the layer dialog's
  `Apply`/`Cancel` decide (before, `Apply` without `Done` lost the changes). A sticky header above the
  item stays visible while scrolling: back to the list, `Prev`/`Next` to the neighbour item (eg. the next
  tile scale) and `Revert` to restore the item as it was when it was opened.
- Carto: copy and paste renderers between the items of the Scale Dependent / Group renderers: `Copy` takes
  the renderer of an item, `Paste` replaces the renderer of another item and keeps its scale range and
  tile scale (eg. the label renderer of the small scales with blockout text and an abbreviation field).
  The clipboard lasts for the Carto session, so it also works between layers; feature renderers only
  between layers of the same geometry type.
- Value Map and Quantity renderer: option `Query only features of these classes (faster)` (default off).
  Only the features of the classes are queried from the data source (`KATEG IN ('A','B')`, Quantity:
  the class ranges), instead of loading every feature and drawing only some. Useful with scale
  dependent renderers whose small scale levels leave out classes (eg. no Gemeindestraßen at 1:1.000.000).
  Not available with "All other values" / a default symbol, for other than text/integer (Value Map) or
  numeric (Quantity) fields and with more than 500 classes (the option is greyed out with the reason).
  Scale Dependent and Group renderers combine the restrictions of their items active at the map scale
  (OR); an item without restriction means no restriction. Labels drawn in the same query must agree,
  otherwise the query is not restricted. Used for map drawing (Carto, map services, raster tile caches)
  and for vector tile caches, so both contain the same features.
- Simple/Advanced label renderer: option `Only label features drawn by the feature renderer` (Behavior,
  default off). A feature is labeled only if the feature renderer of the layer draws it at the map scale
  (Value Map: a class with a symbol or "All other values", Quantity: a range or the default symbol, Scale
  Dependent / Group: an item active at the scale), eg. no labels for the Gemeindestraßen a Value Map leaves
  out at 1:1.000.000. The labels take over the query restriction of the feature renderer, so with `Query
  only features of these classes` the label query (same or own pass, vector tiles) stays restricted.
- Carto: in the TOC the legend of a layer with tile scale items is grouped by tile scale (`1:1.000`, …), the
  level of the current map scale is highlighted. Only the Carto TOC, published legends are unchanged.
- Carto/Explorer: the attribute table status line shows the total, e.g. `Loaded 100 of 12,345 items`.
  The count runs in the background when the table opens or its filter changes (layer filter and table
  filter), only for classes that can count in the database; otherwise the text stays `Loaded 100 items`.
- Carto network search: every kind of the result has a colour of its own (supply: Supplied green,
  Multiple amber at the same size, Not supplied red and larger; Start/Source, To, Blocked, Boundary,
  outage Disabled/Dead and violations by severity each defined) and the report shows a legend with one
  row per kind that occurs (colour, name, count, length of lines). Per row: hide/show in the map (stays
  hidden when the same search runs again, resets with another operation), zoom, and select their
  features (replaces the selection of their layers, Ctrl adds; helper nodes are skipped; a snackbar
  says how many features in how many layers). A row expands to its nodes and lines (first 200), each
  zoomable, for every operation.
- Carto network search: operation `feeders` (Trafo → Abzweig): sources picked like supply sources
  (empty = sources of the network module or tier), branch edge types, "Show open edges". Lines are
  coloured by branch (default) or by source from a qualitative palette (Set1, Set3, Paired); Multiple
  lines red, open lines grey dashed. The legend lists the branches grouped by source (collapsed with
  more than 5 sources), each with colour, edge count, length, hide/show, zoom and select.
- Carto network search: `Download` saves the result as GeoJSON in the browser, and every legend row
  (kind, branch or source) has a download of its own with only its nodes and lines. Users don't need
  access to the network directory on the server; the `GeoJSON` button that wrote into its `results`
  folder is gone.
- WebApps start page: config section `Home` with `Title`, `WelcomeText`, `LogoUrl`, `NoAccessText`
  (shown to signed in users without a gView role) and `Links` (footer links, replace the default
  documentation and GitHub links). `CustomTiles` have a `Visibility`: `admin` (default, as before),
  `user` or `public`. See [Configuration of gView.WebApps](https://docs.gviewonline.com/en/setup/config-webapps.html#config-webapps-home).
- GeoJson services, phase 1 (see [GeoJson Service](https://docs.gviewonline.com/en/spec/geojson_service/index.html)):
  - Query: CQL2 filters (`"filter": { "cql2": ... }`, a string is CQL2-Text, an object CQL2-JSON; the CQL2 code of
    OGC API, now shared in `gView.Interoperability.Extensions`, with a new CQL2-JSON parser). GET parameters `where`,
    `filter` + `filter-lang`, `bbox` + `bbox-crs`, `outFields`, `outCRS`, `orderBy`, `objectIds`, `limit`, `offset`,
    `command`, `returnGeometry`. `exceededLimit` in the feature collection tells whether there are more features.
  - Edit responses carry `objectIds` (for inserts the new ids).
  - GetMap is rendered by the shared `MapImageRenderer` (like GeoServices export); the response has `rotation`.
- GeoJson services, phase 2:
  - `.../layers` and `.../layers/{layerId}`: extent (in `crs`), description, edit operations, the properties with
    length, nullable, editable and domain (range, values, dictionary), and the renderer in a simple form (single,
    categories, classes or other) with colors and a legend image per class, so clients can color features themselves.
  - `.../identify` (GET/POST): the features of several layers at a point (tolerance in pixels) or in a line/polygon;
    `layerOption` visible (visible and in scale of the client's map), top or all; `layers` like GetMap (+id/-id).
  - Capabilities: `layers` and `identify` in `supportedRequests` (clients ignore requests they don't know), layer type
    of each layer.
- GeoJson services, phase 3:
  - Query command `statistics`: count, sum, min, max, avg, stddev, var with `groupBy`, `having` (a CQL2 filter on the
    result rows, evaluated in memory by the new shared `CqlEvaluator`), `orderByFields`, `limit`/`offset`; the
    statistics run in the database where possible (`IStatisticsTableClass`), else in memory, as for GeoServices.
  - `.../applyEdits`: adds, updates and deletes of several layers in one transaction (all or nothing; one database);
    an optional `version` per update/delete is checked first (412). The version is the ETag of OGC API - Features
    (`OgcApiFeatureService.FeatureETagAsync`), so both APIs lock with the same value; the response has the new ids
    and versions.
- GeoJson services, phase 4:
  - `.../api`: an OpenAPI 3.1 description of the service with the operations the user has the rights for; the
    schemas come from the request/response classes. `?f=html` shows it with Scalar (served locally, `lib/scalar`),
    to read and try out every request. The examples are filled with values of the service (full extent and CRS of
    the map, the layers visible by default, the first queryable layer, the map center for identify), so a request can
    be sent right away, as with the request forms of Browse Services; `type` is a constant of each request schema and
    numbers are typed as numbers (Scalar filled in empty strings before). The applyEdits example inserts one feature
    (a point, line or small square at the map center) into the first layer that allows inserts. Browse Services links
    it ("API").
  - GetMap: `layerDefs` (an extra filter per layer, where clause or CQL2, on top of the definition query) and
    `highlight` (object ids per layer, drawn on top). Invalid filters answer 400 before rendering.
  - Query, identify, find: `returnGeometry=centroid` (a point inside polygons, at half the length of lines),
    `maxAllowableOffset` (generalized geometries) and `geometryPrecision` (rounded coordinates).
  - `.../find`: searches a text in the text fields of several layers (case-insensitive, contains or exact), only
    in the features each layer shows; needs the right query.
- OGC API - Features Part 4: optimistic locking. `GET .../items/{featureId}` returns an `ETag`
  (hash of id, CRS84 geometry and properties, the same for every `crs` and format); `PUT`, `PATCH` and
  `DELETE` with `If-Match` answer `412 Precondition Failed` when the feature was changed in the
  meantime. Without `If-Match` nothing changes. CORS exposes `ETag` and `Location`. The OpenAPI document
  names the `ETag` header of the feature response.
- gView Server UI: test map of a service for admins (`Test map` in the admin bar of the service page,
  `/BrowseServices/TestMap/{folder@service}`). It drives one interface at a time like a client: WMS 1.3.0,
  WMTS 1.0.0, WFS 2.0.0 (GeoJSON), OGC API (Maps, Features), GeoServices REST (MapServer) or GeoJson. It reads the
  capabilities first (layer tree with checkboxes, extents, CRS), then draws one map image per view and
  identifies on click (attribute tables per layer, geometries highlighted; WMS with a choice of
  `INFO_FORMAT`, HTML/XML only as text).
  - WMTS: one tile cache at a time with its styles, shown in the CRS of its grid (no reprojection in the
    browser); the tiles of a view are one log entry with a table of all tiles (status, time, size).
  - WFS: like a desktop client, GetFeature per view for the checked feature types (type names as the
    capabilities advertise them, limit per type), drawn as vectors; a click selects loaded features. A
    notice shows when the geometries are not in the requested `SRSNAME`.
  - OGC API: the map of the checked collections, identify with `items` around the click.
  - `Features in extent` (GeoServices, GeoJson, OGC API): bbox query of the checked layers with a limit of
    100 or 1000 per layer, with a hint when more features are available.
  - Capabilities pointing to another host than the page (online resource) are shown in a notice; the
    requests go to this server unless `Use URLs as advertised` is checked.
  - Who may use it: `security:test-map` in mapserver.json, `admin` (default: manage users from the admin
    networks), `users` (also logged in users) or `all` (also anonymous visitors of public services);
    always only for services the user has access to. `Test map` is next to `Explore` on the service page.
  - Starts in the CRS of the service, a selector offers the other CRS of the interface (reprojection test).
    Start extent: the last one used, the initial extent, the full extent, the world.
  - A new view aborts the running map request; a counter shows how long the server renders.
  - Request log: time, interface, operation, method, status (also GeoServices errors with HTTP 200),
    duration, size, content type; details with the parameters, a preview of the response, copy URL, copy as
    curl (with a `<TOKEN>` placeholder for secured services, never the login) and open in a new tab.
  - The requests use the login cookie; `Test as anonymous` sends them without it, to check what
    anonymous clients get.
  - OpenLayers 10.11 and proj4js 2.23 are served locally (libman), the CSP is unchanged; proj4
    definitions come from the projection database of the server.

## Changed

- WFS rebuilt (phase 1 of the WFS modernization): WFS 2.0.0 is new and the primary version (link on the service
  page), 1.1.0 and 1.0.0 stay. All three versions use the same feature pipeline as OGC API Features (shared
  `FeatureReader`, `CrsReference`, `OgcCollectionLayer` in `gView.Interoperability.Extensions`), so the feature
  types are the feature collections of the OGC API (`gv:c{layerId}`, only visible layers outside checkbox group
  layers, without the object id as attribute).
  - GML is written with an XmlWriter as valid GML 2.1.2 (1.0.0), 3.1.1 (1.1.0) or 3.2 (2.0.0): lines and polygons
    as MultiLineString/MultiPolygon (GML 2) or MultiCurve/MultiSurface (GML 3) with closed rings and holes grouped
    by outer ring, `gml:pos`/`gml:posList` in GML 3, `gml:id` for every GML 3.2 geometry, values in invariant
    culture and ISO dates, null values omitted. DescribeFeatureType writes the matching XSD (geometry property
    named after the shape field, typed properties). 2.0.0 offers GML 3.2, 3.1.1 and 2.1.2, 1.1.0 GML 3.1.1 and 2.1.2.
  - CRS and axis order: without SRSNAME the features come in the advertised default CRS (the CRS of the map).
    WFS 1.0.0 is always x/y; 1.1.0 and 2.0.0 use x/y for `EPSG:xxxx` and the axis order of the authority for
    `urn:ogc:def:crs:EPSG::xxxx` and `http://www.opengis.net/def/crs/EPSG/0/xxxx` (e.g. lat/lon for EPSG:4326,
    north first for EPSG:31256). The srsName of the response echoes the notation of the request; DefaultSRS/
    DefaultCRS and OtherSRS are written as URN in 1.1.0/2.0.0. The same rule applies to `BBOX` (new for KVP, with
    an optional CRS as 5th value).
  - Requests: KVP parameters are URL decoded and case insensitive (a `FILTER` per GET works now), `TYPENAMES`,
    `COUNT`/`MAXFEATURES`, `STARTINDEX` (single feature type), `SRSNAME`, `OUTPUTFORMAT`; POST XML for all three
    versions; GetCapabilities negotiates the version (`ACCEPTVERSIONS`, default 2.0.0).
  - Errors are OWS exception reports (`ServiceExceptionReport` for 1.0.0) with exceptionCode and locator, for
    2.0.0 with HTTP status 400/404/501/500; internal errors only with the generic message and error id.
  - GetFeature responses are no longer logged as a whole (only the request); about 5 times faster for 2000 features.
  - Filters (phase 2): Filter Encoding 1.0/1.1 and FES 2.0 (`ogc:`, `fes:` or no namespace, `PropertyName` or
    `ValueReference` with or without `gv:` prefix or path) are parsed into the CQL2 syntax tree of OGC API Features
    and written as SQL by the same translator: comparison operators (with `matchCase="false"`), `PropertyIsLike`
    with `wildCard`/`singleChar`/`escapeChar`, `PropertyIsBetween`, `PropertyIsNull`/`PropertyIsNil`, `And`/`Or`/`Not`;
    literals are converted to the type of the property (a non-numeric literal for a numeric field is an
    `InvalidParameterValue`), only queryable properties can be filtered (date/boolean fields only for data sources
    with a known SQL dialect). Spatial operators `BBOX`, `Intersects`, `Within` (was handled as Contains) and
    `Contains` with GML 2/3.1/3.2 geometries (Envelope/Box, Point, LineString, Polygon with holes, Multi*) are allowed
    once, at the top level or in a top-level `And`; filter geometries follow the axis order rule of their srsName
    (without srsName the CRS of the request). Other operators (temporal, functions, DWithin, ...) answer
    `OptionNotSupported`. `ResourceId`, `GmlObjectId`, `FeatureId` and KVP `RESOURCEID`/`FEATUREID` (also without
    `TYPENAMES`) select features by `c{layerId}.{objectId}`.
  - `SORTBY` (KVP `NAME DESC,VALUE` or `NAME A`, XML `SortBy`) with the object id as last key for stable pages,
    `PROPERTYNAME` (only the listed properties; the geometry only if listed).
  - Paging and counting: `RESULTTYPE=hits` (1.1.0 `numberOfFeatures`, 2.0.0 `numberMatched`), `numberMatched` also
    for results (a count query; switch off with `mapserver-defaults:wfsNumberMatched: false` in mapserver.json or per
    service with `NumberMatched` in the WFS export metadata), `next`/`previous` links for KVP requests, `STARTINDEX`
    across several feature types. The capabilities advertise the new operators, `hits`, `ImplementsResourceId` and
    `ImplementsStandardFilter`.
  - GeoJSON (phase 3): `OUTPUTFORMAT=application/json` (also `application/geo+json`, `json`, `geojson`) in all
    versions, advertised for 1.1.0 and 2.0.0: a FeatureCollection with `numberMatched`, `numberReturned`, `timeStamp`,
    next/previous `links` and feature ids `c{layerId}.{objectId}`; coordinates are always x/y (lon/lat), a `crs` member
    names the CRS if it is not WGS84. The GeoJSON writer of OGC API Features moved to
    `gView.Interoperability.Extensions` and is shared.
  - Stored queries (2.0.0): `GetFeatureById` (`STOREDQUERY_ID=urn:ogc:def:query:OGC-WFS::GetFeatureById&ID=c0.12`
    or `wfs:StoredQuery`) returns the feature without a collection (GML 3.2 or a GeoJSON Feature), `404 NotFound` if
    there is none; `ListStoredQueries` and `DescribeStoredQueries` describe it. No own stored queries.
  - Documentation: [WFS interface](https://docs.gviewonline.com/en/server/manual/wfs.html)
    ([deutsch](https://docs.gviewonline.com/de/server/manual/wfs.html)); design decisions in
    [ADR 0005](docs/adr/0005-wfs-on-the-ogc-api-feature-pipeline.md).
  - Checked once against the official OGC schemas (WFS 1.0.0/1.1.0/2.0, GML 2.1.2/3.1.1/3.2.1, Filter/FES, OWS):
    capabilities, DescribeFeatureType, GetFeature (points, lines, polygons, several types, hits), GetFeatureById,
    stored queries and exception reports of all versions are valid. Fixed on the way: the `xlink` prefix is declared
    in GML responses (the default `xlink:type` attributes failed schema validating .NET clients), and the 1.1.0
    exception report uses the OWS 1.0 `language` attribute instead of `xml:lang`.
  - The admin test map uses WFS 2.0.0: `SRSNAME`/`BBOX` in URN notation (axis order of the CRS) and GeoJSON output,
    so it needs no axis swap of its own anymore; `numberMatched`/`next` tell whether a view has more features.
- gView Server UI navigation: one way to the services instead of three. The start page and the sidebar
  show `Services` (formerly Browse Services) and `Manage`; the catalogs GeoServices REST and OGC API are
  a row of endpoint links with copy buttons on the start page. A click on a service in the list opens
  the new service page (`/BrowseServices/Service/{folder@service}`, the former interfaces page
  `ServiceInterfaces/...` redirects there): resources (MapServer, FeatureServer, NetworkServer),
  public or secured, number of layers and running since. `Connect` shows the interfaces as tabs in
  the groups OGC Standards (OGC API, WMS, WMTS, WFS), Esri compatible (GeoServices REST, ArcXML) and
  gView (GeoJson), each with the URL a client needs (copy button), a short hint for QGIS/ArcGIS Pro and
  the other requests collapsed. `Explore` opens the GeoJson pages of the service (formerly the target of
  the click in the list), administrators get `Manage` (opens Manage at the service: `/Manage#service=...`)
  and `Delete`. The service pages have a breadcrumb Services › folder › service › Explore. The
  interpreters mark their primary URL (`InterpreterCapabilities.Capability.IsPrimary`).
- WebApps start page redesigned: hero with contour lines, a big `Sign in` button and the apps as locked
  tiles for visitors who are not signed in (a click signs in and opens the app: `/login?returnUrl=...`,
  only local paths), a hint for signed in users without a gView role, larger app tiles, a `System`
  section for administrators (used memory, warning when no authentication is configured) and a footer
  with links. The forms login honours the return url too.
- Carto/Explorer about dialog in the same look (contour lines instead of the background image); the
  LizardTech/MrSID credits are removed.
- gView Server start page: the same hero with contour lines as the web apps start page (same product family).
  The about page too, with links to the documentation and GitHub; the LizardTech/MrSID credits
  (`_lics/credits.xml`) are removed.
- Geometry: SpatialNET packages updated to 0.10.0-preview.9.
- Vector Tile Cache data source (`gView.DataSources.VectorTileCache`): tiles are decoded with SpatialNET.IO
  (`Mvt.Decode`, gzipped or not) instead of the `mapbox-vector-tile` package and its GeoJSON detour; the
  WebMercator meters are converted to WGS84 directly into gView geometries (holes as `Hole`). Behaviour,
  connection string and the GL style workflow (Explorer tool, MxlUtil) are unchanged. `mapbox-vector-tile`
  and `GeoJSON.Net` are no longer dependencies.
- Polygon labels (`SimpleLabelRenderer`, `ChartLabelRenderer`): all polygons now take the SpatialNET path
  that was only used for polygons with more than 12000 vertices before (the limit where Clipper and the ring
  raster became too slow or crashed). The label point is found first (`FastPolygonLabel`) and the polygon is only
  clipped if that point is not visible; for a collision the alternative points come lazily
  (`FastAlternativePolygonLabelsLazy`, at most 32, 20 pixels apart; `ISmartLabelPoint.AlternativeLabelPointsLazy`),
  and the classic raster is lazy too. Benchmarks per feature: polygons cut by the map edge or completely visible
  need about 1/10 to 1/40 of the time, large polygons (100000 vertices) 0.5 ms instead of 4-15 ms; a dense map
  with many label collisions draws its labels 15-30% faster. The alternative point positions differ from before and
  fewer alternatives are tried, so about 10% fewer labels are placed in very dense maps. The limit is the setting
  `GeometryEngineOptions.LabelSpatialNetMinVertices` (environment variable
  `GVIEW_LABEL_SPATIALNET_MIN_VERTICES`, default 0 = all polygons; `int.MaxValue` = classic path only,
  12000 = the old behaviour). The alternative points can be tuned with
  `GeometryEngineOptions.LabelAlternativeSeparationPixels` (`GVIEW_LABEL_ALTERNATIVE_SEPARATION_PIXELS`, default 20)
  and `GeometryEngineOptions.LabelMaxAlternatives` (`GVIEW_LABEL_MAX_ALTERNATIVES`, default 32): a smaller distance
  places more labels in dense maps but needs more label engine checks, a larger one is faster.
- Tile service metadata: `renderTilesOnTheFly` can be set in the metadata editor (YAML).
- OGC API: the API page (`/api?f=html`) shows the OpenAPI document with Scalar instead of Swagger UI, served
  locally (`lib/scalar`, no CDN, works without internet access; developer tools, AI agent and telemetry off). `lib/swagger-ui`
  is removed.
- GeoServices REST `export`: renders with the shared `MapImageRenderer` of WMS and OGC API Maps
  (same size limits, rotation, transparency); the extent still follows the aspect ratio of the image.
- GeoJson services: responses write the bounding box as `bbox`, as in the specification (GetMap, features with
  `returnGeometry=bbox`); before `bBox`. Requests accept both (names are case-insensitive). ⚠ Clients that read
  `bBox` case-sensitively have to use `bbox`.
- THIRD-PARTY-NOTICES regenerated (389 packages; new: the nuke build project `_build`, which is not part of the
  deployed apps, and SpatialNET 0.10.0-preview.9).

## Fixed

- WFS: type names as advertised in the 1.1.0 capabilities (`wfs:c0`) returned an empty FeatureCollection, GetFeature
  returned the geometries in the CRS of the data instead of the advertised DefaultSRS (also with SRSNAME in KVP
  requests), GML 3 coordinates were written north first for `EPSG:xxxx`, and the content type `text/xml;
  subtype=gml/...` is now sent as a valid media type (`subtype="gml/3.1.1"`). See the WFS entry under Changed.
- WMS GetFeatureInfo: the features of `INFO_FORMAT=application/json` (and `application/vnd.ogc.gml`) had their
  geometries in the CRS of the data (e.g. MGI/Austria) instead of the CRS/SRS of the request (e.g. EPSG:3857).
  They are now projected into the request CRS; the GeoJSON FeatureCollection names it in a `crs` member (coordinates
  stay x/y, also for WMS 1.3.0 EPSG:4326) and GML uses it as `srsName`. The content types of `text/plain` and GML
  GetFeatureInfo responses were swapped (`text/plain` came as `application/vnd.ogc.gml` and GML as `text/html`).
  The admin test map highlights WMS identify results again.
- Raster layers: the layer opacity was drawn inverted since the Skia 3.x update (`RenderRasterLayer` drew with
  `1 - Opacity/100`), so a raster layer with Opacity 100 % (no transparency) was invisible. This hit every raster
  source of a GL style map (`OnMapLoadedEventHook`/`VtcRasterLayer` sets `raster-opacity` × 100), e.g. a hillshade
  basemap. Opacity is now drawn as set in the layer settings (100 % = opaque, 0 = not set = opaque); the print
  renderer (`PrinterMap`) does the same.
- Carto: the layer settings dialog did not open for raster sources of a GL style map (`VtcRasterLayer` had no
  parameterless constructor for the dialog's working copy, the error was swallowed). Its raster settings
  (interpolation, opacity, transparent color, filter) are now used when drawing; an opacity set there wins over the
  style's `raster-opacity`.

- Network build with `separateTiers`: points of different tiers that a line end connects to (e.g. a transformer
  of MS that is a source of NS and an NS box at its place) are merged by the TOC also with `nodeConflicts` =
  `Error`; before, the build stopped with a conflict. Points of the same tier stay a conflict.
- Network build: a validation rule with an unknown `tier` (or type) no longer stops the build; it is a warning, the
  validate step reports it. Refresh metadata warns when it changes the `sources` of a tier with separate tiers
  (they decide where lines connect on build: build again).
- Network REST (`.../networkserver/{op}`): a POST with a JSON body (`"f": "json"`) returns the result instead of the
  form; the form only comes without parameters. The time limit (`Network:TimeoutSeconds`) also covers reading the
  geometry and attributes of the result, the description and the forms no longer wait for a search slot, and the
  wait for a slot is limited (503). Networks built by an older version answer "rebuild network" instead of an
  internal error. Reloading a service opens its network again.
- Network REST: results with few nodes but many edges (e.g. `feeders` of the whole network: ~9.000 sources,
  ~1 million edges, ~900 MB JSON) are cut at `Network:MaxResultNodes` too (`exceededLimit`); before only the
  nodes counted.
- Network build: helper nodes that round to the same tolerance cell get the id of their exact location
  instead of a counter, so their ids no longer depend on how many came before them. Only which of the helper
  nodes in one cell keeps the cell id still follows the order of the build.
- OGC API - Features Part 4: `PATCH` accepts a JSON merge patch without `"type": "Feature"` (RFC 7396), as
  QGIS sends it; before, changing attributes or geometries in QGIS failed with 400.
- GeoServices REST: errors with a status (e.g. 503/504 of network searches) carry it as `code` instead of
  always `999`; the response stays HTTP 200 as in ArcGIS.
- Editing: updates and deletes of object ids that don't exist answer 404 (GeoServices, GeoJson); before, they reported
  success.
- Editing (GeoServices REST `updateFeatures`, `deleteFeatures`, `applyEdits` and GeoJson services): updates and
  deletes only touch objects the layer shows; an object id outside the definition query of the layer is an error
  (404). Before, a user who may edit a filtered layer could change or delete any object of its feature class.
  GeoJson errors keep the status of the error (e.g. 404) instead of always 400.
- GeoJson services (`/geojsonservice/v1/...`), found while checking the specification:
  - Features carry `"type": "Feature"` (GeoJSON, RFC 7946); without it clients such as Leaflet did not take them as
    features.
  - Capabilities: the layer operations are `supportedOperations` as specified (were written `suportedOperations`). ⚠
    Clients that read the misspelled name have to use `supportedOperations`.
  - Legend: `layerType` of each layer was always empty.
  - GetMap with `format=jpg`: the content type is `image/jpeg` (was `image/jpg`, not a registered MIME type).
  - Coordinates: a latitude beyond ±90° in a geographic `crs` (e.g. projected coordinates sent as EPSG:4326) in a
    spatial filter, identify or edit geometry is a 400 with the parameter and the range; before, the projection
    failed with an internal error (500). Longitudes beyond ±180° stay allowed.
  - `crs` as a bare EPSG code (`crs=4326`, `"name": "4326"`) works everywhere; map, layers and capabilities answered
    "Can't create spatial reference system" before, query and identify already accepted it.
  - Query on a layer id that doesn't exist answers 404, on a layer without a table (e.g. a group layer) 400; before,
    both returned an empty feature collection.
  - Missing rights and token errors are an `ErrorResponse` like all other errors: HTTP 403, or HTTP 401 with
    `errorCode` 499 (token required) or 498 (invalid token). Before, they came as HTTP 200 with the error object of
    GeoServices REST (`{ "error": { "code": ... } }`). ⚠
  - Rights: `.../query/{layerId}` and `.../features/{layerId}` needed no right besides the access to the GeoJson
    interface (the layer id was taken as operation): a user with only the right map could query and edit. Now query
    needs query, features/applyEdits need edit. Also in v8.
  - GetMap: `layers` per GET (`layers=0,1,2`, as in the specification) failed; `-id` hid the other layers of the
    group of the layer too (`-0` hid layer 1 of the same group).
  - Query: CQL2 filters found fields only by their alias, so a field with an alias was rejected by its name (e.g.
    `GISKEY`); statistics fields took a matching alias before the name. Both now go by the field name.
    `orderBy`/`orderByFields` with `DESC` (`EW DESC`) were rejected as unknown field names.
  - Browse Services: the request forms (`BrowseServices/GeoJsonRequest`) failed with "invalid or missing antiforgery
    token" when the browser had cookies; the form now carries the token. Booleans and enums show their default
    (e.g. `Transparent` of GetMap) instead of the first option, and the values are HTML encoded.
  - Features: `PUT` (update) never worked (the object id of the feature was not taken); inserts, updates and deletes
    run through the shared `FeatureEditService` in one edit session (all or nothing, if the database supports it),
    polygons are made valid, a delete without or with invalid object ids answers 400 instead of 500.
  - Query: where clause parameters as in the specification (`@value1` with the key `value1`; keys with `@` still
    work), numbers and booleans as literals, string literals and unknown names untouched; a spatial filter with only
    `bbox` was always rejected ("Set either geometry or bbox"); `objectIds` together with a spatial filter are no
    longer ignored; `distinct` with a spatial filter is an error instead of being ignored; invalid object ids and GET
    parameters answer 400.
  - Legend: `POST` is allowed (as specified and in the capabilities); the symbol size is limited to 1024 pixels and
    the dpi to the max dpi of the service.
- Pipe Network Trace node: the source and branch ids (`sourceOid`, `branchOid` and the id fields) are also
  found for layers with blanks in their names (e.g. `Geoschematischer Hausanschluss`).
- Carto: select boxes in dialogs opened from another dialog (e.g. `Order by ...`, `Label Style ...`
  and `Set Value Field ...` of the renderers) opened behind the dialog.
- Tile service: tiles rendered on the fly (vector and raster) failed with "file used by another process" /
  "access denied" when clients requested the same tile several times at once. A tile is now rendered once per
  process for concurrent requests (`TileCacheFile`), written via a temp file without overwriting, a locked cache
  file counts as not cached, and a failed cache write is only logged: the tile is delivered anyway.
- Vector tiles: layers whose scale range ends exactly at a cache scale were in some tiles and missing
  in others (scale computed per tile differed in the last digits); all tiles of a level now use the
  level's scale.
- Geometry: `PointCollection`/`MultiPoint` can be enumerated as `IEnumerable<IPoint>` (the
  generic enumerator threw `NotImplementedException`).
- Carto: a touch pinch zoom past the last resolution no longer resets the map to the world extent
  (max. zoom was off by one, the zoom is now clamped in the coordinate system).
- gView Server: services added by publishing get the full path of their mxl, so their `.settings`
  are written next to it instead of into the working directory.
- Network module: keeps its loaded config when the server calls `OnCreate` after `Load`.

## Security

gView Server hardening for internet-facing installations, see
[Security gView.Server](https://docs.gviewonline.com/en/setup/security-server.html).
**Breaking changes are marked (⚠).**

- First admin: a first login no longer creates the admin (anyone could take over a fresh
  installation). The admin comes from `GVIEW_ADMIN_USER`/`GVIEW_ADMIN_PASSWORD` or the login page
  asks for a one-time setup code that the server writes to the log (`AdminSetupService`). ⚠ A fresh
  installation needs one of the two.
- Passwords: PBKDF2-SHA256 instead of a single SHA256 (`SecureCrypto.HashPassword`); old hashes
  keep working and are replaced on the next successful login. Constant time comparisons.
- Login lockout per user and per client ip for the manage login, token login, `generateToken`
  and Basic auth (`LoginThrottleService`, `security:login`: 10 failures in 5 minutes lock for
  15 minutes); also for wrong setup codes.
- Unauthenticated side effects removed: `Manage/Collect` needs an admin, `Manage/Services` reloads
  only after the auth check, the legacy `RemoveMap`/`GetMetadata`/`SetMetadata` urls use the
  request credentials instead of always running anonymously. Usernames from requests can no
  longer leave the login folder (`ToLoginFile`).
- New `security` section in `mapserver.json` (`SecurityOptions`):
  - Reverse proxies: `X-Forwarded-For`/`-Proto` only from `security:known-proxies`/`known-networks`
    (default loopback and the private networks) via ASP.NET `ForwardedHeaders`; the own
    `XForwardedMiddleware` is gone. ⚠ A proxy on a public address must be entered.
  - HSTS for https requests and with `force-https` (also `security:force-https`), optional
    `https-redirect`.
  - Admin networks: `/manage`, publishing in `/browseservices` and the legacy publishing urls only
    answer to `security:manage:allowed-networks` (default loopback and the private networks,
    `"*"` = everywhere, with OIDC only if configured), others get a 404. Startup warning if the
    admin networks are restricted but no proxies are configured. ⚠ Admin access from outside
    needs an entry. The read only pages of `/browseservices` (service list, capabilities,
    service interfaces, GeoJSON preview) stay public, they are the service browser for clients;
    they still apply the access rights of each service.
  - CORS only for the services (`security:cors:allowed-origins`), never for admin and login pages.
- Cookies and CSRF: auth cookie `SameSite=Lax`; state changing requests to Manage and BrowseServices
  sent with cookies need an antiforgery token (sent by `site.js` for every jQuery request, Carto
  publishing with an `Authorization` header is not affected).
- Security headers: `nosniff` and `Referrer-Policy` everywhere, `X-Frame-Options: DENY` and a CSP
  on the admin and login pages.
- Sessions: every token from a login carries a security stamp (`LoginStamp`, hash of `<user>.lgn`
  and `<user>.stamp`); a password change or **Sign out everywhere** (new, sidebar) ends all
  sessions and tokens of the user. Admin sessions last 8 hours instead of 24
  (`security:manage:session-hours`) and are renewed while active. ⚠ Tokens issued before this
  version are invalid: users log in again, clients request a new token.
- Bearer tokens: an expired or invalid token issued by gView (`Authorization: Bearer …`) is rejected as *Invalid
  Token (498)* in every interface, as url tokens already were; before, the request silently ran as anonymous, so a
  client didn't notice its token had expired (public services) or got "forbidden" instead of a reason to renew it.
  GeoServices REST answers HTTP 200 with `error.code` 498 (as ArcGIS), the GeoJson service HTTP 401 with `errorCode`
  498, OGC API HTTP 401. Bearer tokens of other issuers or no JWT (e.g. set by a proxy) are still ignored, with a
  warning in the log. ⚠ Clients with an expired token have to request a new one also for public services.
- OGC API: token errors and missing rights from the authentication (also invalid url tokens) are its exception
  JSON with HTTP 401 (`WWW-Authenticate`) or 403; before, HTTP 200 with the error object of GeoServices REST.
- GeoJson service `.../token`: errors (unknown client, server error) are answered with HTTP status 400/500 instead
  of 200.
- Url tokens: work again (`UrlTokenAuthenticationMiddleware` never set the user), are stored
  hashed (`sha256$`, plain text tokens are hashed on first use), listed as `token-name~(hidden)`
  and shown only once after create/recycle. A wrong url token is an *Invalid Token (498)*.
- Logs: tokens, passwords, secrets, url tokens and `Authorization` values are masked in the gView
  service logs (`MaskSecrets`); security events (failed/refused logins, lockouts, refused admin
  requests, admin setup, sign out everywhere, configuration warnings) are logged with the
  category `gView.Server.Security`.
- Limits:
  - WFS `GetFeature` returns at most the `MaxRecordCount` of the service, also without
    `MAXFEATURES` ⚠; `Features2GML` wrote one feature more than the limit. A `MaxRecordCount`
    of 0 means "not set" (default 1000), there is no "unlimited" value ⚠.
  - Vector tile glyphs are cached per resolved installed font instead of per requested font
    stack, so any number of font stacks cannot fill the disk.
  - Request bodies up to 50 MB for Kestrel, IIS and forms (`security:max-request-body-mb`).
  - Optional rate limit per client ip for the services (`security:rate-limit`, off by default).
  - Map images (WMS, GeoServices export/legend, ArcXML, GeoJson service, OGC API Maps) are never
    larger than 16384 pixels, even if the service or `mapserver-defaults:maxImageWidth/Height`
    allow more (warning at service load); larger requests are scaled down as before
    (`ImageSizeLimits`). Width/height ≤ 0 are a protocol error, also for WMS `GetFeatureInfo` and
    GeoServices `identify`.
  - Dpi of map requests limited by `mapserver-defaults:maxDpi` (default 600) ⚠, larger values are
    clamped (the image size stays).
  - Capabilities report the real image limits: WMS 1.3.0 `MaxWidth`/`MaxHeight` (was always
    8000), GeoServices and GeoJson service (`maxImageWidth`/`maxImageHeight` were swapped).
- SQL injection through public service parameters closed (also in 8.26.4001, details there):
  where clauses from GeoServices (`where`, `layerDefs`, `definitionExpression`), ArcXML and the
  GeoJsonService are checked against a SQL token allowlist (`SqlWhereClauseValidator`, more
  functions via `security:sql:allowed-functions`); order by, field lists and renderer fields from
  requests only accept fields of the table; WFS filter literals are escaped and parsed; request
  and layer filters are always combined as `(a) AND (b)`. ⚠ `layerDefs` and
  `definitionExpression` with other functions, subqueries or unknown fields are rejected.
- WFS: the KVP `FILTER` parameter is parsed as filter XML instead of being loaded as url or file
  path (also in 8.26.4001).
- WMS `GetFeatureInfo` with `INFO_FORMAT=xsl/{name}.xsl`: only a file name of `a-z 0-9 _ . -`
  in `{etc}/wms/getfeatureinfo/xsl` is accepted, other values (`..`, paths, urls) are an
  `InvalidFormat` error (`WMSParameterDescriptor.GetInfoFormatXslPath`); no more loading of
  arbitrary XML/XSL files on the server. The stylesheet is loaded without DTDs, `xsl:include`/
  `xsl:import`, `document()` and scripts.
- XML input (ArcXML, WFS POST, `SLD_BODY`, SLD, OGC filter/GML) and responses of remote services
  (WMS/WFS/ArcIMS/gView clients) are parsed without DTD processing and without resolving external
  resources (`XmlDocumentExtensions.LoadXmlSafe`, `SafeXml`): no entity expansion
  ("billion laughs"), no XXE.
- Docker images (`gview-server-base`, `gview-server`, `gview-webapps`) run as the non-root user
  `app` (UID 1654); `/app/_config`, `/etc/gview` and `/etc/gview-repository` belong to this user. ⚠ Mounted volumes must
  be writable for UID 1654. The outdated .NET 6 `src/gView.Server/Dockerfile` was removed.
- Error messages: the services no longer pass internals (exception texts with paths, connection
  data, SQL, database messages, stack traces) to clients. `MapServerException` texts (written for
  clients, incl. auth and SQL check errors) are still returned; every other error is answered with
  `internal server error (id: xxxxxxxx)` and the full exception is logged with the same id
  (`ExceptionExtensions`, `ServiceRequest.ErrorId`). ⚠ Clients that showed the error texts now
  show the generic text.
  - GeoServices: no stack trace for `NullReferenceException`, unknown errors are code 500 (was
    999 "unknown error" or 400 without logging), `layerDefs` parser details are no longer
    returned, FeatureServer `applyEdits`/`addFeatures`/... report database errors with the id
    only, `generateToken` errors stay readable.
  - Map images: render exceptions were drawn into the image with message and stack trace; the
    server now draws the generic text and logs the exceptions (`ServiceMap`), Carto still shows
    the details.
  - ArcXML (`<ERROR>` with stack trace), WMS/WMTS/OGC controller, WMTS and tile service tiles
    (error text in the tile), vector tiles, MapServer and VTC controllers, `MapServerInstance`,
    token login page, OGC API (also `OgcApiException` 500 with database messages) and GeoJson
    service (now with id and stack trace in the log).
  - ArcXML and MapServer `<ERROR>` texts are XML escaped.
- Two-factor login (TOTP, RFC 6238) for the admin form login (`TwoFactorService`,
  `security:manage:two-factor` = `off` | `optional` (default) | `required`):
  - After the password the login asks for the 6 digit code of an authenticator app; between the
    two steps the browser only holds a 5 minute "pending" cookie without rights. ±30 s clock
    drift, a used code is refused (replay), wrong codes count like wrong passwords (lockout),
    5 wrong codes go back to the password.
  - New page **Two-factor login** (sidebar, `Manage/TwoFactor`): set up with QR code (QRCoder,
    rendered on the server, no CDN) or manual key, confirm with a code, 10 recovery codes shown
    once (copy/download); new recovery codes, new device, disable (only `optional`). Setting up,
    replacing and disabling end all other sessions of the admin (new security stamp). The setup
    has 10 minutes to scan the QR code and confirm a code, and "sign out everywhere" or a new
    password ends a running setup.
  - `required`: admins without a second factor set it up right after the password; existing
    sessions of admins without one end.
  - Stored in `<user>.2fa` next to `<user>.lgn`: secret encrypted with the server certificate
    (`crypto0`), recovery codes hashed. Emergency reset: delete the file, or
    `GVIEW_ADMIN_RESET_2FA=user1,user2` (or `*`) at startup (warns on every start while set).
  - Token users (Basic auth, `/token`, url tokens, Carto publishing) and OIDC admin logins are
    not affected. Issuer name in the app: `security:manage:two-factor-issuer`. Startup warning
    if `security:manage:allowed-networks` is `"*"` and two-factor login is not `required`.
- Build: new nuke target `Audit` (runs before `Compile`): all projects of server, webapps and
  cmd (read from `project.assets.json`) are checked with
  `dotnet list package --vulnerable --include-transitive`; vulnerable packages from
  `--audit-fail-level` (default `high`) on fail the build, lower ones are warnings, native
  packages (SkiaSharp, HarfBuzzSharp, SQL client SNI) are listed with their versions. Hotfix
  despite a new advisory: `--skip Audit`.

## 9.26.4301

## Added

- Geometry: spatial filters (intersects, contains, within) of data sources without native
  spatial filtering (Shape, GeoJSON, FDB fallback, OGC, event tables, feature cache) can run
  on SpatialNET predicates ([ADR 0002](docs/adr/0002-spatialnet-as-geometry-engine.md)).
  The envelope relations, including the map envelope filter of map drawing and labelling,
  always stay on gView's box test. Opt-in with the environment
  variable `GVIEW_SPATIALNET=relation` (or `all`) or
  `GeometryEngineOptions.UseSpatialNetForSpatialRelation`; off by default. Results follow
  DE-9IM: touching geometries intersect, and a filter polygon whose hole lies inside a
  feature does not contain it.
- Geometry: `Buffer` of points, multipoints, polylines and polygons can run on SpatialNET
  (opt-in with `GVIEW_SPATIALNET=buffer` or `GeometryEngineOptions.UseSpatialNetForBuffer`;
  off by default). Multipoints and polylines are buffered in one pass, and buffers are exact
  in geographic coordinates: the classic buffers round to 0.001 map units (Clipper), so in
  degrees small buffer distances vanish.
- Geometry: merging polygons (`Algorithm.MergePolygons`, `Algorithm.FastMergePolygon`,
  `Polygon.Union` with a polygon) can run on SpatialNET (opt-in with `GVIEW_SPATIALNET=merge`
  or `GeometryEngineOptions.UseSpatialNetForMerge`; off by default): one union of all
  polygons instead of pairwise merging, exact in geographic coordinates.
- Geometry: clipping polygons to an envelope (map highlighting, raster footprints, polygon
  labels, `Clip.PerformClip`, `Polygon.Clip`) can run on SpatialNET (opt-in with
  `GVIEW_SPATIALNET=clip` or `GeometryEngineOptions.UseSpatialNetForClip`; off by default),
  exact in geographic coordinates. Polylines keep gView's own envelope clip.

- GeoServices REST: query operation supports `outStatistics` and `groupByFieldsForStatistics`
  (MapServer and FeatureServer) with `count`, `sum`, `min`, `max`, `avg`, `stddev` and `var`
  (sample formula), several group-by fields, `orderByFields` on group-by fields / statistic
  names, `resultOffset` / `resultRecordCount` on the aggregated rows. Field names are checked
  against the table fields; incompatible parameters (`returnIdsOnly`, `returnCountOnly`,
  `returnDistinctValues`, `returnExtentOnly`) are rejected.
  - New interface `IStatisticsTableClass`: FDB SQLite / PostgreSql / SqlServer, PostGIS,
    SQL Server Spatial and SDE aggregate with a SQL `GROUP BY` (plain attribute filters).
    All other data sources, and spatial / object id filters, are aggregated in memory
    (`StatisticsAggregator`).
  - New map service property `MaxStatisticsRecordScan` (default 1,000,000): max. number of
    records an in-memory aggregation may read.
- GeoServices REST: layers of MapServer and FeatureServer report `supportsStatistics` and
  `supportsAdvancedQueries` (and the same flags in `advancedQueryCapabilities`) for feature
  layers and tables. `advancedQueryCapabilities` is now also part of MapServer layers.
- Carto: map settings offer REST capabilities (Statistics, Pagination, Order By, Distinct,
  Query Extent, Dynamic Legends, Dynamic Layers) per map service and per layer, each
  Auto / On / Off. A layer setting overrides the service setting; capabilities that are
  switched off are also rejected by the query operation.
- New test project `gView.Framework.Data.Tests`.
- GeoServices REST: `dynamicLayers` of the export operation accept more renderers.
  - `uniqueValue` (`ValueMapRenderer`, several fields via `ManyValueMapRenderer`) and
    `classBreaks` (`QuantityRenderer`), both with `defaultSymbol` and legend labels.
  - Symbols: `esriSFS` hatch styles (`HatchSymbol`) and `esriSFSNull`, `esriSLSNull`,
    `esriPMS` with `imageData` (png / jpeg / gif, max. 512 KB; `url` is not supported).
  - `labelingInfo`: `minScale` / `maxScale` (`ScaleDependentLabelRenderer`) and `labelPlacement`
    for points / lines (text alignment).
  - Layer drawingInfo (`classBreaks` for `QuantityRenderer`, hatch styles) is written as well.
  - Unsupported renderer types (`heatmap`, `dotDensity`, ...) no longer hide the layer: the
    renderer of the layer is used.
  - New tests in `gView.Interoperability.GeoServices.Tests`.

## Changed

- Buffer queries (`BufferQueryFilter`) merge all buffers once at the end instead of uniting
  the growing result with every single buffer.

## Fixed

- GeoServices REST: `uniqueValue` drawingInfo no longer contains the internal
  "all other values" key as a value.
- Geometry: `Polygon.Difference` and `Polygon.SymDifference` compute the difference and the
  symmetric difference. Before, both computed the intersection. They now run on SpatialNET
  ([ADR 0002](docs/adr/0002-spatialnet-as-geometry-engine.md)); `SymDifference` with a
  non-polygon throws `NotSupportedException`.
- Geometry: `Polyline.Intersect`, `Difference`, `SymDifference` and `Union` are implemented
  (on SpatialNET) instead of throwing "not implemented". The in-place variants throw
  `NotSupportedException` when the result is not a polyline (e.g. polyline ∩ point); the
  variants with an `out` result return it as it is.
- Geometry: `Polygon.Intersect` with a polygon, polyline or points computes the intersection
  (on SpatialNET). Before, it returned `null` (`out` variant) or changed nothing. With a
  polyline or points, the in-place variant throws `NotSupportedException`. With an envelope
  it clips as before.

## 8.26.4001

## Added

- FDB SQLite: native SpatiaLite / GeoPackage geometry storage. A SQLite FDB file is then
  also a valid SpatiaLite / GeoPackage (opens directly in QGIS / GDAL): `FDB_SHAPE` geometry
  blob + SQLite R-Tree instead of the gView BinaryTree. The New-Dataset dialog offers
  GeoPackage (default) / SpatiaLite / Classic, `CreateDatasetCommand -geometry_storage`
  accepts `SpatiaLite | GeoPackage`, and DataExplorer shows the storage type plus a
  "Rebuild spatial index" tool. The never-released WKB storage type was removed.
- New project `gView.DataSources.GeoPackage`: GeoPackage datasource without `mod_spatialite`
  (GPB geometry + gView-maintained R-Tree).
- FDB: fast `ITableClass2.ExecuteCount` (SQL `COUNT`) for SpatiaLite / GeoPackage / PostGIS /
  SqlServer storage, used by `returnCountOnly` queries.
- GeoServices REST: layer fields report `nullable` (from the database schema, new
  `IField.IsNullable`) and `editable` (layer allows INSERT/UPDATE in the editor module), for
  MapServer and FeatureServer layers.
- GeoServices REST: insert/update accept ISO 8601 date strings (`2024-05-17T10:30:15Z`,
  `…+02:00`) in addition to epoch milliseconds and the existing text formats.
- New test projects `gView.DataSources.PostGIS.Tests` and
  `gView.Interoperability.GeoServices.Tests`.
- gView Server: OGC API - Features (read access) for every map service, new project
  `gView.Interoperability.OgcApi` (docs: `src/docs/*/server/ogcapi.md`).
  - Part 1 Core, Part 2 CRS by Reference, Part 3 Queryables + queryables as query parameters,
    JSON/GeoJSON and HTML, OpenAPI 3.0 definition per service (`/api`, Swagger UI with `?f=html`).
  - URLs `/ogcapi/{folder}/{service}/...` (`_` for the root folder), `/ogcapi` lists all
    services. Feature layers are collections `c{layerId}`, the feature id is the OID.
  - New access rule interface `_ogcapi` (+ `query` for features). Missing rights return real
    `401` (with `WWW-Authenticate: Basic`) / `403` status codes.
  - New marker interface `ISupportsQueryPaging` for feature classes that page natively
    (PostGIS, SpatiaLite, GeoPackage, MSSql, FDB, MongoDb); other sources (e.g. Shape) are
    paged by skipping records.
- New test project `gView.Interoperability.OgcApi.Tests`.
- OGC API - Features: CQL2-Text filter (`filter`, Part 3 Filtering): comparisons (also
  property-property), `AND`/`OR`/`NOT`, `IS NULL`, `LIKE`, `BETWEEN`, `IN`, `CASEI`,
  `DATE(...)`/`TIMESTAMP(...)` and boolean literals. Property filter query parameters use the
  same translation and now also support date and boolean fields.
- OGC API - Maps (Part 1): `/map` (service, `collections=` selects layers) and
  `/collections/{id}/map` with `bbox`/`bbox-crs`, `crs`, `width`/`height`, `scale-denominator`,
  `mm-per-pixel`, `transparent`, `bgcolor`, PNG/JPEG and `Content-Crs`/`Content-Bbox` headers.
  Raster layers are now collections too (map only). New access type `map` for the `_ogcapi` interface.
- OGC API - Features Part 4 (editing): `POST` items (`201` + `Location`), `PUT` (replace),
  `PATCH` (JSON merge patch) and `DELETE` item, `Content-Crs` for the body geometry, `OPTIONS`
  with an `Allow` header from the layer's edit statements and the user's `edit` right (used by
  QGIS). Edits run in an edit session (transaction) if the data source supports it.
- New `FeatureEditService` (`gView.Interoperability.Extensions`): the edit rules of GeoServices
  REST FeatureServer (edit statements, insert/update validation, projection into the feature
  class CRS, geometry cleaning, edit sessions), now shared by GeoServices REST and OGC API.
- New test project `gView.Interoperability.Extensions.Tests`.
- New `MapImageRenderer` (`gView.Interoperability.Extensions`): the map image rendering of
  WMS GetMap, now shared by WMS and OGC API - Maps.
- New interface `ISupportsSqlDialect` (`SqlDialect` PostgreSql / SqlServer / SQLite) on PostGIS,
  MSSql, SpatiaLite, GeoPackage and FDB feature classes, used to write dialect specific date and
  boolean literals.

## Fixed

- PostGIS / GeoServices REST: inserts dropped all attributes of tables with upper-case columns.
  Insert/Update now resolve field names from the table schema (case-insensitive fallback)
  instead of rewriting them per `UseDatasetNameCase`.
- PostGIS / GeoServices REST: date columns.
  - `time`, `timetz`, `datetimeoffset`, `DateOnly` columns are read as date fields (`real` as
    float), all date/time values are returned as epoch milliseconds.
  - Writing dates no longer fails with Npgsql's strict `DateTime.Kind` checks: values are
    adapted to `timestamp` / `timestamptz` / `date` / `time` / `timetz` columns.
  - New PostGIS date fields are created as `timestamp` (was `time`); pgFDB add/alter field
    used the invalid type `datetime`.
- PostGIS: `nullable` is read with `CommandBehavior.KeyInfo` (Npgsql only fills `AllowDBNull`
  then); OGC DB schema reader tolerates `DBNull` in `IsIdentity` and no longer adds a second
  ID field.
- OGC DB `CreateFeatureClass`: `classNameLower/Upper` only changes the table name (columns
  keep their case), `fieldNamesUpper/Lower` is applied; `CREATE TABLE` uses the quoted
  `DbTableName`, `AddGeometryColumn` gets schema and table separately.
- GeoServices REST (QGIS): FeatureServer spatial queries without `inSR` use the map's
  display SRef (returned zero features before); MapServer `fullExtent` is reprojected into
  the display SRef; ExportMap returns `extent.spatialReference` and no longer throws without
  a `layers` parameter.
- FDB SQLite: GeoPackage spatial queries were truncated under `LIMIT`;
  `RepairNativeSpatialIndex` now refills the GeoPackage R-Tree.
- SpatiaLite import: polygons repaired by `ST_MakeValid` keep only their polygon parts (were
  dropped as `GEOMETRYCOLLECTION`).
- FDB import: null geometry checks for PostgreSQL / SQLite / SqlServer.
- DataExplorer: a newly created object appears without a manual refresh.
- Carto: in the Scale Dependent (Label) Renderer and Feature Group Renderer property pages,
  changes made through a modal dialog (e.g. symbol, rotation, label expression) were not
  applied. The renderer items are now only rebuilt when the renderer instance changes, not on
  every re-render. [Issue #45](https://github.com/jugstalt/gview-gis/issues/45)

## Changed

- `gView.Cmd`: exits with `2` on exception and `1` when the command fails (was always `0`);
  exceptions are printed in red.

## Security

- GeoJson services: `.../query/{layerId}` and `.../features/{layerId}` needed no right besides the access to the
  GeoJson interface (the layer id was taken as the operation): a user with only the right map could query and, on
  editable layers, insert, update and delete. Now query needs the right query and features the right edit.
- gView.Server: SQL injection through public service parameters closed.
  - Where clauses from requests (GeoServices `where`, `layerDefs` for export/identify,
    `dynamicLayers[].definitionExpression`, ArcXML `where` of GET_FEATURES and GET_IMAGE layer
    queries, GeoJsonService `where`) are checked against an allowlist of SQL tokens
    (`SqlWhereClauseValidator`, replaces the blocklist in `CheckWhereClauseForSqlInjection`):
    fields of the layer's table, string/number/date literals, `NULL`, `TRUE`/`FALSE`, comparison
    operators, `AND OR NOT IN LIKE ESCAPE IS BETWEEN`, parentheses, `+ - * /` and the functions
    `UPPER LOWER CHAR_LENGTH TRIM CAST EXTRACT CURRENT_DATE CURRENT_TIMESTAMP`. Subqueries,
    `UNION`, `;`, comments, variables and other functions are rejected with status 400; the
    message names the rejected token, not the SQL. `1=1` (Esri clients) stays allowed.
  - Additional functions can be allowed in `mapserver.json`:
    `"security": { "sql": { "allowed-functions": [ "ROUND" ] } }`.
  - **Behavior change:** `layerDefs` and `definitionExpression` were not checked before.
    Expressions with other functions, subqueries or unknown fields are now rejected.
  - Order by (GeoServices `orderByFields`, WFS `SortBy`): only `field [ASC|DESC]` with fields of
    the table.
  - Field lists (GeoServices `outFields` and `returnDistinctValues`, ArcXML `subfields`, fields
    used by renderers from GeoServices `dynamicLayers`, ArcXML GET_IMAGE and WMS `SLD_BODY`):
    only fields of the table (field functions like `SHAPE.STArea()` only if the table defines
    that field). The old check could be bypassed with tabs instead of spaces.
  - WFS filter: string literals are quoted with doubled quotes, numbers are parsed, dates and
    booleans validated, property names checked against the feature type. `PropertyIsBetween` and
    `PropertyIsNull` are supported now, `Not` no longer loses the negation.
  - GeoJsonService: string parameters of the attribute filter are quoted with doubled quotes.
  - Request filters and the service's layer filter are always combined as `(a) AND (b)`, so an
    `OR` in the request can no longer bypass the layer filter.
- WFS: the KVP `FILTER` parameter was loaded with `XmlDocument.Load(string)`, i.e. as url or
  file path (server side requests, local files). It is now parsed as filter XML without DTD
  processing and external resources; `<Filter>` with and without the ogc namespace is accepted.
- New test project `gView.Framework.OGC.Tests`.

## 8.26.3602

## Added

- New datasource `gView.DataSources.SpatiaLite` (`SpatiaLiteDataset`, plugin
  `975bcd88-bee4-43ed-a82c-ba10e0b45500`): opens and **edits** stand-alone SpatiaLite
  (`geometry_columns` + SpatiaLite blob) and GeoPackage (`gpkg_*` metadata, handled in
  mod_spatialite "amphibious" mode) files - `*.sqlite` / `*.db` / `*.sqlite3` / `*.gpkg`.
  Built on the shared `OgcSpatialDataset` pipeline like the PostGIS provider, so
  query / insert / update / delete all go through the common code path; single-part
  geometries are promoted (`CastToMultiPolygon` / `-LineString` / `-Point`) into strictly
  typed multi-geometry columns on write. Schema management too: `Create()` makes a new
  empty database (`*.gpkg` &rarr; `gpkgCreateBaseTables()`, otherwise
  `InitSpatialMetaData()`), and `CreateFeatureClass()` / `DeleteFeatureClass()` add and
  remove layers in both formats (GeoPackage via the `gpkgAddGeometryColumn` /
  `gpkgAddGeometryTriggers` / `gpkgAddSpatialIndex` helpers plus the `gpkg_contents` /
  `gpkg_geometry_columns` rows; SpatiaLite via `AddGeometryColumn` / `CreateSpatialIndex`).
  GeoPackage specifics: the geometry column is
  read through `CastAutomagic()` (raw GPB blobs are invisible to `MbrIntersects` /
  `Extent` even in amphibious mode), written through `AsGPB()` so the stored blob stays
  spec-compliant, and the connection sets `PRAGMA trusted_schema=ON` so the GPKG
  RTree / feature-count triggers don't fail edits with "unsafe use of ST_IsEmpty()".
  Awkward field names survive the round-trip: `DbParameterName` sanitises the bind-token
  (OSM-style `mtb:scale:uphill` no longer breaks inserts with `near ":scale": syntax
  error`), and `SelectCommand` builds its column list from `QuerySubFields` instead of a
  space-split so a field name containing a space (`some name`) still reads back.
  - The spatial SQL comes from the native `mod_spatialite` extension, loaded per
    connection via `SpatiaLiteNative`. It is located, in order, from the
    `GVIEW_MOD_SPATIALITE` environment variable, `runtimes/<rid>/native/` next to the
    output, a local QGIS / OSGeo4W install, or `PATH`; on Windows its dependency DLLs
    (geos, proj, …) are pre-loaded from its own folder. The extension itself is **not**
    committed to the repo (see `src/gView.DataSources.SpatiaLite/runtimes/README.md`).
  - Blazor DataExplorer: browse to a SpatiaLite / GeoPackage file and expand it to its
    feature classes (`SpatiaLiteExplorerObject` / `SpatiaLiteFeatureClassExplorerObject`).
    "Create new" makes a fresh database in the current folder (`.gpkg` name &rarr;
    GeoPackage, otherwise SpatiaLite), and the file node is a valid paste target for the
    "Copy / Paste feature class" tool (runs `CopyFeatureClassCommand` in the background).
    `SpatiaLiteDataset` also implements `IFileFeatureDatabase` (with an `Open(connstr)` /
    `GetDataset(connstr)` that accept a file path or a `Data Source=…` string, as the
    CopyFeatureClass parameter builders call them), so pasting a feature class onto a
    plain folder offers "SpatiaLite / GeoPackage" as a target format and prompts for the
    new file name. `IFileFeatureDatabase` gains a defaulted `IsFolderBased` (`true` for
    the existing directory-of-files databases, `false` here) that the Paste tool uses to
    decide whether it needs to ask for a file name. `CreateFeatureClass` no longer emits
    a spurious `UNIQUE constraint failed: spatial_ref_sys.srid` when the SRID is already
    registered.
  - "Create new" ribbon entries are now ordered by `Priority`.
- New test project `gView.DataSources.SpatiaLite.Tests` (needs a real `mod_spatialite`:
  `GVIEW_MOD_SPATIALITE`, QGIS/OSGeo4W, or `libsqlite3-mod-spatialite`).

- GeoServices REST FeatureServer: implemented the `applyEdits` operation so third-party clients
  (QGIS in particular, ArcGIS Pro optionally) can edit through the FeatureService.
  - Layer level `.../FeatureServer/{layerId}/applyEdits` with `adds` / `updates` / `deletes`
    (the operation QGIS uses to commit a layer's changes in one request). `deletes` accepts
    `1,2,3`, `[1,2,3]` and `[{ "objectId": 1 }]`. Honours `rollbackOnFailure` (per-phase:
    adds and updates each run as one transactional database call; deletes are applied
    per objectId).
  - Service level `.../FeatureServer/applyEdits` with an `edits` array of per-layer
    adds/updates/deletes, returning the ArcGIS-style result array (used by ArcGIS Pro).
  - New DTOs `JsonFeatureServerApplyEditsRequestDTO`,
    `JsonFeatureServerApplyEditsServiceRequestDTO`,
    `JsonFeatureServerApplyEditsServiceResultDTO`; new controller actions
    `GeoServicesRestController.FeatureServerApplyEdits` /
    `FeatureServerApplyEditsService` and the matching routes in `Startup.cs`;
    `GeoServicesRestInterperter` methods `ApplyEdits` / `ApplyEditsService` /
    `ApplyEditsToLayer` sharing the existing add/update/delete logic via new
    `GetFeatureClass` / `GetFeatures` / `CheckEditableStatement` overloads.
  - Editable feature layers now advertise an ArcGIS-style `capabilities` string
    (`Query,Create,Update,Delete,Editing`), `supportsRollbackOnFailureParameter` and an
    `Apply Edits` service method; the FeatureService reports `Editing` in its capabilities.
  - `addFeatures` / `applyEdits` now return the generated `objectId` in `addResults`
    (see `## Fixed`), so QGIS keeps the correct server ids without a layer refresh.

## Changed

- `OgcSpatialDataset` (`gView.Framework.OGC.DB`): the query/edit paths now open their
  ADO connections through a single `OpenConnectionAsync()` seam with a
  `OnConnectionOpenedAsync(DbConnection)` provider hook (default: no-op), instead of
  ~15 inline `ProviderFactory.CreateConnection()` calls. Behaviour for the existing
  PostGIS / MS SQL Spatial providers is unchanged; SpatiaLite uses the hook to load
  `mod_spatialite` (and enable GeoPackage amphibious mode) on every connection.

- GeoServices REST Query (`returnIdsOnly=true`): the response now carries an
  `exceededTransferLimit` property, matching current ArcGIS Server. Without `resultRecordCount`
  all object ids are still returned and `exceededTransferLimit` is `false`; with
  `resultRecordCount` (and `resultOffset`) the response is a page and `exceededTransferLimit` is
  `true` when the page is full. New `JsonObjectIdResponseDTO.ExceededTransferLimit`.

## Fixed

- GeoServices REST FeatureServer `applyEdits` `rollbackOnFailure=true` (the default) now really
  rolls back across adds, updates **and** deletes: a single failing edit leaves the layer
  unchanged, matching ArcGIS Server. New opt-in `ISupportsFeatureEditSession` /
  `IFeatureEditSession` (`gView.Framework.Core.FDB`): a provider runs the whole batch on one
  connection + transaction; the interpreter commits it once (a thrown error disposes the
  session and rolls everything back). Service-level `applyEdits` groups its `edits` by target
  dataset and uses one session per dataset. Wired for gView FDB (SQLite / PostgreSQL / SQL
  Server) and `OgcSpatialDataset` (PostGIS / MS SQL Spatial Geometry+Geography / SDE /
  SpatiaLite); the edit methods gained an `...Internal(...)` overload that optionally runs on a
  caller supplied connection + transaction (`ownConnection` / `ownTransaction` flags, per-feature
  bodies unchanged). Providers without session support (Shape, MongoDB, GML) fall back to the
  previous per-phase behaviour.
- GeoServices REST FeatureServer `addFeatures` / `applyEdits`: `addResults` now carry the
  database generated `objectId`. `IFeatureUpdater.Insert(fClass, features, returnIds = false)`
  gained an opt-in `returnIds` flag &mdash; when `true` the new row id is written back onto
  each `IFeature.OID` via `RETURNING` (PostgreSQL / PostGIS / FDB-PostgreSQL),
  `SCOPE_IDENTITY()` (SQL Server Geometry/Geography, FDB-SQL Server) or
  `last_insert_rowid()` (SQLite/SpatiaLite/GeoPackage, FDB-SQLite), and for SDE the id
  assigned before the insert is kept. `false` (the default, used by every existing caller
  such as FdbImport / CopyFeatureClass) keeps the plain insert statement unchanged. A new
  `OgcSpatialDataset.InsertReturnRowIdStatement` hook carries the per-provider SQL and the
  shared `DbCommand.ExecuteInsertAndApplyId` / `ExecuteInsertAndApplyIds` extensions
  (`gView.Framework.Db.Extensions`) run it and write the ids back; the FeatureServer add /
  applyEdits path passes `returnIds: true`. Providers that do not support it (Shape, MongoDB,
  GML) ignore the flag and `objectId` is then omitted from the response.
- Query `returnCountOnly` / GeoJSON `CountOnly`: the count is no longer capped at the
  service `MaxRecordCount`. For feature classes without a fast `ExecuteCount` (FDB, Shape,
  &hellip;) the fallback iterated the cursor with the normal page limit applied, so
  `where=1=1` reported e.g. exactly `1000`. Count queries now run unlimited (from record 1)
  and the cursor loop only counts, without materialising feature DTOs.

## 8.26.3601

## Added

- New `AdvancedLabelRenderer` (`gView.Framework.Cartography.Rendering`): a `SimpleLabelRenderer`
  subclass with an opt-in `ColorExpression` that resolves a per-feature font colour at render
  time, using the same conditional-script (`@@start` / `@@if` / `@@endif` / `@@end`) machinery
  already used for the label text. An empty expression - or one that doesn't resolve to a
  colour for a given feature - falls back to the text symbol's own colour. Adds the (empty by
  default) `SimpleLabelRenderer.HandleAdditionalLabelRendererBehavior` extension point,
  mirroring `ModifyEvaluatedLabel`; the common `SimpleLabelRenderer` path stays unchanged, with
  no per-`Draw()` colour work when a renderer doesn't use it. Shows up as "Advanced Text
  Renderer" in the label-renderer list.
- `ArgbColor.FromString` / `TryFromString`: new colour notations - bare `R,G,B` and `R,G,B,A`
  (0-255 per channel), `rgb:R,G,B`, and `cmyk(C,M,Y,K)` (0-100 per channel).
- MxlUtil ConvertAprx: recovers per-branch text colour from ArcGIS Pro's rich-text
  `<CLR red=.. green=.. blue=..>` tags. When each If/ElseIf/Else branch (VB or Python) or an
  unconditional expression cleanly wraps its output in a `<CLR>` tag, a parallel colour script
  is built alongside the text script and the layer gets an `AdvancedLabelRenderer` instead of a
  `SimpleLabelRenderer`. Replace/append chains still strip `<CLR>` to plain text as before. The
  "does not evaluate `<CLR>` tags" warning no longer fires when the colour is actually
  recovered.
- Blazor Carto: `AdvancedLabelRenderer` property page - `ColorExpression` is editable wherever
  label renderers are configured (embeds the existing `SimpleLabelRenderer` page and adds a
  colour-expression card).
- Blazor Carto: reworked the label-expression editor dialog (`LabelExpressionDialog`, used for
  both the label expression and the new colour expression).
  - Large monospace, resizable editor instead of a 5-line field; Tab inserts spaces.
  - Field buttons and `@@start` / `@@if( )` / `@@endif` / `@@end` / `@@replace( )` snippet
    buttons insert at the cursor; the field list is filterable.
  - Live "Script mode" detection with a structure check for `@@start` on its own first line, a
    missing `@@end`, and unbalanced `@@if(...)` / `@@endif`.
  - Always-visible "Syntax reference" column (no expander to open); for colour expressions an
    extra column lists every format `ArgbColor.TryFromString()` accepts.
  - Dialog widened to the full content width.

## 8.26.3402

## Added

- New `SvgMarkerSymbol` (`gView.Framework.Symbology`): renders point markers from SVG markup
  (a file path, or a `resource:<name>` embedded map resource) instead of a font glyph, so the
  symbol no longer depends on a font being installed on the rendering server. Rasterized via
  the new `IGraphicsEngine.RasterizeSvg` (Skia2x/Skia3x, backed by `Svg.Skia`) and cached per
  symbol instance; the cache only rebuilds when the requested pixel size changes materially
  (~15%), and rasterizes at a size-dependent oversampling factor so rotated symbols stay crisp
  instead of blurring at small on-screen sizes.
  - Thread-safe: `gView.Server` shares layers/renderers/symbols by reference across
    concurrently handled requests against the same map (`RequireClone() => false`), so the
    bitmap cache is an immutable, atomically-swapped snapshot rather than mutated in place -
    avoiding a use-after-dispose race under concurrent rendering.
  - `GdiGraphicsEngine.RasterizeSvg` (no SVG renderer available under GDI+) now returns a
    generic placeholder marker instead of throwing, so a map using the GDI+ engine still
    renders, just without the actual SVG artwork.
- Blazor Carto: new `ResourcePickerDialog` for picking a map resource (used by
  `SvgMarkerSymbol`/`RasterMarkerSymbol`'s `Filename` property) - shows a thumbnail preview per
  resource and filters the list to the extensions relevant for the property being edited (new
  `PropertyDescriptionAttribute.FileExtensions`), instead of listing every map resource
  regardless of type.
- gView.DataExplorer: new `MxlUtil` entry under `Tools` - runs `gView.Cmd.exe --command MxlUtil`
  in-process. A dialog lets you pick one of the available mxl utilities (`MxlDatasets`,
  `MxlToFdb`, `PublishService`, `ConvertAprx`) and fill in that utility's specific parameters;
  the equivalent command line is shown before execution.
- Font provisioning for gView Server: a new `fonts` section in `_config/mapserver.json`
  (`"fonts": { "directories": [ ... ], "install-to-system": false }`) points the server at one
  or more directories of font files (`*.ttf`, `*.otf`, `*.ttc`). At startup those fonts are
  loaded straight into the graphics engine and resolved by family name during rendering - no
  OS font installation, no elevated rights, identical behaviour on Windows and Linux and in
  containers. New `IGraphicsEngine.RegisterFontDirectory` (implemented for Skia2x/Skia3x via an
  own `SKTypeface` registry with weight/slant matching, and for GDI+ via `PrivateFontCollection`);
  the registered families also show up in `GetInstalledFontNames()`. Optional
  `install-to-system` additionally copies the files into the per-user OS font store
  (`~/.local/share/fonts` + `fc-cache` on Linux, per-user `Fonts` + `HKCU` on Windows) on a
  best-effort basis. New font files require a server restart. See
  `src/docs/design/font-provisioning.md`.

## Fixed

- Blazor Carto: `ResourcesPickerPropertyEditor`'s resource-picker dialog was titled
  "Color Gradient" (copy-paste leftover from `ColorGradientPropertyEditor`) instead of
  describing what it actually does.

- MxlUtil ConvertAprx: converted `CIMCharacterMarker` point symbols could render visibly offset
  from their feature's location.
  - `anchorPoint`/`anchorPointUnits`/`offsetX`/`offsetY` were not read from the CIM at all;
    `AprxMapConverter.ConvertCharacterMarker` now maps them onto the resulting
    `TrueTypeMarkerSymbol`'s `HorizontalOffset`/`VerticalOffset`.
  - Added `GetGlyphCenteringCorrectionFraction`, which renders the marker's glyph offscreen
    through the current graphics engine and measures its actual ink bounds, then corrects for
    it. Many ArcGIS Pro marker/dingbat fonts carry bogus ascent/descent metadata that has
    nothing to do with where the glyph is drawn, which previously threw off
    `TrueTypeMarkerSymbol`'s line-metrics-based centering (`StringAlignment.Center`) even when
    the CIM symbol had no anchor point/offset at all.
- MxlUtil ConvertAprx: stopped forcing every converted map to reference scale 1:1000 and map
  units of meters. ArcGIS Pro only ties symbol/text sizes to ground distance when the author
  explicitly sets a reference scale (most maps never do); forcing one made converted symbols
  resize differently than in ArcGIS Pro as soon as the map was viewed at another scale. `CimMap`
  now reads `referenceScale` from the CIM (falling back to disabled, matching ArcGIS Pro's
  default), and map units are derived from the map's resolved spatial reference instead of being
  hardcoded.

## 8.26.3401

## Changed

- `gView.Server.exe` offline commands (`--publish`, `--remove`, `--catalog`, `--get-metadata`,
  `--set-metadata`): `PlugInManager.Init()` now runs with `InitSilent = true`, so it no longer
  prints one "added ..." line per plugin type to the console.

## Fixed

- `gView.Server.exe --publish`: fixed a `"No maps found in document"` error on every publish. An
  `.mxl` file on disk has a `<MapServer>` root wrapping `<MapDocument>`, but
  `MapServiceDeploymentManager.AddMap` expects a bare `<MapDocument>` fragment as its `mapXml`
  argument - the same unwrapping `BrowseServicesController.AddService` already does for HTTP
  uploads. Added `MxlFile.ExtractMapDocumentXmlAsync` and used it in `PublishCommand` before
  calling `AddMap`.

## 8.26.3303

## Added

- `gView.Deploy`: more command-line parameters, so a profile can be deployed fully
  non-interactively. New: `--product`, `-y`/`--yes`, `--download`/`--skip-download`,
  `--confirm`/`--no-confirm`, `-h`/`--help`, `-v`/`--version latest` (resolves to the newest
  locally available version), and one `--<property-name>` flag per deploy-profile property
  (`--repository-path`, `--server-url`, `--admin-username`, `--admin-password`,
  `--carto-username`, `--carto-password`, `--target-installation-path`).
- `gView.Server.exe` offline/CLI commands: services can now be managed without starting the HTTP
  server (no port is bound). The process reads the full server configuration (DI, plugins,
  `ServicesPath`) exactly like a normal server start, then exits with `0` on success or a non-zero
  code (message on `stderr`) on failure:
  - `--publish --mxl <mxl-file> --service <folder/servicename>`: validates the MXL, renames its
    first map to `folder/servicename`, and writes `.mxl`/`.meta` to `ServicesPath`.
  - `--remove --service <folder/servicename>`: deletes `.mxl`/`.svc`/`.meta` of the service from
    `ServicesPath`.
  - `--catalog [--format text|xml|json]`: lists all registered services (root level plus one
    folder level); defaults to text output.
  - `--get-metadata --service <folder/servicename> [--out <path>]`: prints the service's `.meta`
    XML, or writes it to a file with `--out`. An empty result (no service/no metadata) is not an
    error.
  - `--set-metadata --service <folder/servicename> --metadata <xml-file>`: writes the given XML as
    the service's `.meta` and reloads the service.
- `MapServiceDeploymentManager`: `GetMetadata`/`SetMetadata` now have identity-based overloads (in
  addition to the existing user/password ones), and their shared file-I/O logic was factored out
  into private helpers so both the HTTP and the new CLI commands go through the same code path.

## 8.26.3302

## Added

- MxlUtil ConvertAprx: ArcGIS Pro VBScript-like label expressions are now translated into gView
  label expressions instead of always falling back to a warning. Handles:
  - plain string literals and `&`/`+` concatenation of literals, `[Field]` references, and
    `vbNewLine`/`vbCrLf`/`vbTab`
  - `round(...)` calls, mapped onto gView's existing `[Field:F2]`-style format placeholders
  - ArcGIS Pro rich-text formatting tags (`<CLR>`, `<BOL>`, `<ITA>`, `<UND>`, ...), stripped since
    gView label symbols can't render per-run text formatting
  - `Function ... If/ElseIf/[Else] ... End Function` branching, including `and (... or ...)`
    groups and `[Field] = "Value"` / `<> "Value"` comparisons, reduced to gView's
    `@@start/@@if/@@endif/@@end` conditional-line mini-script. Every conditional reduction is
    exhaustively verified against the original VB semantics before being accepted, so an
    unsupported shape always falls back to the previous warning instead of risking wrong output.
  - chained VB `Replace(...)` calls, mapped onto the existing `@@replace(search,replacement)`
    mini-script command
- Testing: added an xUnit test project layout (`src/tests/<Project>.Tests`) and test coverage for
  `SimpleScriptInterpreter`, `AprxLabelExpressionParser`, `AprxMapConverter` and `AprxReader`.

## Fixed

- `SimpleScriptInterpreter`: nested `@@if(...)/@@endif` now uses a proper condition stack instead
  of a single flag, so an inner `@@endif` no longer incorrectly re-enables content that's still
  inside an outer, false `@@if`.
- MxlUtil ConvertAprx: a label's fallback to its first `fieldNames` entry (used when no
  `expression` is set) is now bracketed as `[Field]` before the "is this a plain field reference?"
  check, so a plain field name is no longer misrouted into the expression parser and flagged as a
  "complex" expression.

## 8.26.3102

## Fixed

- PostGIS/MSSqlSpatial/Sde: the generated-feature-id fallback introduced in 8.26.3101 could
  incorrectly kick in for `SdeFeatureClass` and `MSSqlSpatial.Featureclass` even when a perfectly
  valid, numeric id field was found, because they resolve their id field via their own logic
  instead of `OgcSpatialFeatureclass.ReadSchema()` and never updated `HasIntegerIdField`
  accordingly. Both now set the flag correctly, so real database ids are used again where
  available.

## 8.26.3101 (Corrupt, update to 8.26.3102!)

## Fixed

- PostGIS: Feature classes whose id/primary-key column is not numeric (e.g. `varchar`/GUID `gid`,
  or a real primary key of type `oid`) could silently load zero features, without any visible error.
  - Primary-key detection now also recognizes `oid` columns, not just `integer`/`bigint`.
  - If no numeric id column can be found at all, features now load with a generated feature id
    (always negative, so it can never be confused with a real database id) instead of disappearing.
  - Errors that occur while reading rows are no longer swallowed silently.

## 8.26.2205

Using .NET 10

## Added

- WebApps: Usability
  - Carto:
    - Context Menus on TOC Items (Layers/Map)
    - Layer Source (Layer settings): Layer and dataset can changed inside app
    - ...

- Server: GeoServices an serve and edit SDE Layers with Z- and M-Values

- Reading WKB from DB: Support auf Curves. Curves can be read (converted internally to simple lines)

- Labeling Engine:
  - Feature Priority: Features (Geometry of geo-object) can take a priority
    in labeling to avoid label to overlap this features.
  - Some bugfixing in labeling engine: in edge cases an overlapping of 
    labels was possible

- Graphics Engine: Skia upgrade to SkiaSharp 3.x

## 7.x

Using .NET 9
If you run *gView Server* on Microsoft Internet Information Server (IIS) note the following:

If the gView Server ApplicationPool is not running under a system account such as ``LocalSystem``, you must set the ``Load User Profile`` option to ``True`` for this ApplicationPool 
under ``Advanced Settings…`` in the ``Process Model`` section. Otherwise, the application may encounter issues accessing the ``*.pfx`` certificate. 
In that case, the application will terminate with an error message upon startup.

## Unreleased
## Added
## Fixed

## 7.25.4901
## Added

- Toc Ordering in GeoServices Rest Services is the same as in gView.Carto now.

## 7.25.4601
## Added

- WebApps: GaphicsEnginge is configurable via `graphics-engine` in `gview-webapps.config` in the same way as in `mapserver.config`.
  - `gdiplus`
  - `skia` (default) 
  
  ``` javascript
  "graphics": {
			"rendering": "skia"
  }
  ```
## Fixed

## 7.25.4401
## Added

- ``GeoServices Rest``: Implemented `/queryLegends` endpoint to retrieve 
  optimized legends for layers in a map service (only symobls within the current map extent).

## 7.25.3601
## Added

- ``mapserver.config``: Added support for ``CriticalErrorLevel``
  [Online Documentation](https://docs.gviewonline.com/en/setup/config-server.html)

## Fixed

- Bug: Publish services from gView.Carto to gView.Server failed (400: Badrequest)

## 7.25.3301
## Added

- Introduced additional System-Rotation-Types: (geographic - 0 => north, arithmetic - 0 => east)

## 7.25.3201

## Fixed

- Manage Map Datasets Dialog Width: [Issue #40](https://github.com/jugstalt/gview-gis/issues/40)]

## 7.25.1901

### Added

```
**************************************************************
*                                                            *
*                    !! Upgrade to NET 9 !!                  *
*                                                            *
**************************************************************
```

-   Installation of dotnet-9.x-hosting-bundle required on windows servers.

-   **Label Renderer:** Expression supports formatting for `number` and `date` types.
    `[FIELD:0.00]` or `[FIELD:yyyy-MM-dd]` will format the field value.
    [Online Documentation](https://docs.gviewonline.com/en/webapps/carto/labeling.html#simple-text-renderer)

-   **Layer Query Definintion:** supports `Order By`.
    You can now define the order of the features during the rendering by using the `orderBy` property in the layer properties dialog (`Filter`)
    [Online Documentation](https://docs.gviewonline.com/en/webapps/carto/layersettings.html)

-   **Projection:** Parallel coordinate transformations on the fly when using `proj-engine=ManageProj4Parallel`
    [Online Documentation](https://docs.gviewonline.com/en/setup/config-server.html)

-   **Projection:** Intoduced gridshifts for transforming to WGS84.
    (still in beta)


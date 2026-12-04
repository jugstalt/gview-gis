---
status: accepted
---

# KML, DXF, and a streaming GML with the WFS client

gView reads KML and DXF only through its OGR dataset, which needs the native GDAL libraries in every installation, so neither the Pipe plugin nor a plain gView server has them. The GML dataset loads the whole file into an `XmlDocument`, reads a `.gml` only with its `.xsd` next to it, knows GML 2 best and writes GML 2 elements. The WFS client is part of the WMS dataset and speaks only WFS 1.0.0 with GML 2: no paging, so a WFS 2.0 server with a limit of 10,000 features answers with the first 10,000 and nothing says that more exist. Yet KML comes from Google Earth and many authorities, DXF from every surveyor and CAD department, GML from cadastres, INSPIRE and every WFS. FME reads and writes all of them. This is step 6 of the roadmap toward FME (step 5 is ADR 0011). ADR 0010 left the extension table of Pipe's file sources open for exactly these formats.

The WFS server rebuild (ADR 0005) brought `GmlGeometryReader` and `GmlGeometryWriter` in `gView.Framework.OGC`: they read GML 2, 3.1 and 3.2 with every coordinate notation, write all three, and apply the axis order by the notation of the srsName. The new datasets build on them, on `System.Xml` and on `System.IO.Compression`. No new library.

## Decisions

### Three dataset projects on a shared base, all plain gView datasets

- **`gView.DataSources.Files`** holds what the three file formats share: the dataset that scans a file once and reads it on demand, the database that writes new files, the where clause evaluated through CQL2. **`gView.DataSources.Gml`**: the rewritten GML dataset and the WFS client. **`gView.DataSources.Kml`**: KML and KMZ. **`gView.DataSources.Dxf`**: DXF. Each is a normal gView dataset plugin, so Carto, the DataExplorer and the server get them, not only Pipe.
- The GML dataset and database keep their plugin GUIDs (`DBABE7F1-…`, `93474BC6-…`), so maps that use GML still open. KML, DXF and WFS get new GUIDs.
- They read and write **2D**: Z values are dropped, as everywhere in Pipe.
- They **insert only**: a file is created and filled, never updated in place (as Target File of ADR 0010). Update and delete are refused with a message that says so.
- The DataExplorer gets explorer objects for them. The OGR objects for KML and DXF are removed; OGR stays for the formats only it reads.

### GML: streaming, versions 2 to 3.2, schema optional

- **Reading streams** with `XmlReader`: a feature is parsed, filtered and handed on, and memory stays the same for 10 MB or 10 GB. Opening a file scans it once for the feature types, their count, envelope and schema; the scan is kept per file (path, size and time of change). Each query reads the file again, with the envelope of the query checked before the geometry is built. There is no spatial index: a GML file is for transport, not for maps that are panned.
- **Versions**: GML 2.1, 3.1 and 3.2 are read, in a `wfs:FeatureCollection` (1.x `gml:featureMember`, 2.0 `wfs:member`) or a `gml:FeatureCollection`, also several feature types in one file: each becomes a feature class. Geometries are what `GmlGeometryReader` reads: points, curves, surfaces and their multi forms, with `coordinates`, `pos` or `posList`. Arcs and other curve segments are not read; such a feature keeps its properties and gets no geometry, and the reader logs how many.
- **The schema is optional**: with an `.xsd` (named by `xsi:schemaLocation` or next to the file) the field types come from it. Without one they are guessed from the first 1,000 features of the scan, as Write Features guesses (ADR 0010), so a lone `.gml` opens. Remote schema locations are never fetched.
- **Writing** is GML 3.2 of the simple features profile (level 0): a `wfs:FeatureCollection` with `wfs:member` as the WFS 2.0 server of gView writes it, and an `.xsd` beside it. Features are written to the file as they are inserted; Flush closes it. The srs is written as `urn:ogc:def:crs:EPSG::<code>` with the axis order of the authority (ADR 0005), so EPSG:4326 is lat/lon, as the standard says and GDAL and QGIS expect.
- **Axis order on reading** follows the notation of the srsName, the rule of ADR 0005: `EPSG:<code>` is x/y, the `urn` and `http` forms use the order of the authority.

### WFS client: 2.0 with paging

- A dataset **WFS** reads feature types of a WFS server through the streaming GML reader. GetCapabilities asks for 2.0.0 first and takes 1.1.0 or 1.0.0 when the server offers no more.
- **Paging**: with WFS 2.0 and `ImplementsResultPaging` the features come in pages of `count` (the server's `CountDefault`, at most 10,000) with `startIndex`, one page after the other while the cursor reads, so a million features never sit in memory. Without paging there is one request; when the server reports `numberMatched` above `numberReturned`, the class sets a warning (`LastWarning`, the `LastErrorMessage` of the dataset and a trace) that the result is cut.
- **Filters**: the envelope of a query becomes `BBOX`. A where clause is translated into Filter Encoding (FES 2.0, or Filter 1.1 for older servers): comparisons, `AND`, `OR`, `NOT`, `LIKE`, `IS NULL`, `IN`. Anything else fails with the part it couldn't translate. It is never filtered on the client, because that would load the whole feature type to keep a few features.
- The srs is requested in the notation `urn:ogc:def:crs:EPSG::<code>`, and the axis order follows ADR 0005.
- **Authentication**: none, Basic, or a header (e.g. an API key), in the connection string. A password may be a secret reference of gview-pipe (ADR 0033); Pipe resolves it before it opens the dataset.
- The WMS dataset keeps the service types WFS and WMS_WFS for stored maps, but uses the new client for them. The old WFS classes and the old GML dataset code are removed, and so are the XSD-generated WFS classes once nothing uses them (WMS GetFeatureInfo still does, ADR 0005).
- Read only: WFS-T is not written. Writing goes to databases or files.

### KML and KMZ

- **Reading**: every `Placemark` of the document, in `Document` and `Folder` at any depth, and of a KMZ the first `.kml` of the archive (`doc.kml` by convention). KML is always EPSG:4326, longitude/latitude.
- **One feature class per kind of geometry**: `points`, `lines` and `polygons`, the ones with no feature left out. A KML mixes kinds freely, while a gView feature class has one. A `MultiGeometry` of one kind is a multipart feature of that class; a mixed one gives a feature in each class with the same properties. `gx:Track`, models and overlays are skipped and logged.
- **Fields**: `name`, `description`, `folder` (the path of the folder names, e.g. `Lines/2026`), and one field per value of `ExtendedData`. `SimpleData` of a `Schema` take the type of its `SimpleField`; `Data` values are text. Styles are not read.
- **Writing**: KML 2.2 with one `Placemark` per feature: `name` from the field `name` if there is one, the other fields as `ExtendedData` with a `Schema`, so the types survive the round trip. The geometry is projected to EPSG:4326 (Write Features already projects into the srs of the feature class). A file name ending in `.kmz` writes the KML zipped as `doc.kml`.
- Network links are never followed.

### DXF: an own lean reader and writer

- **Reading**: ASCII DXF of every version from R12 on. Binary DXF and DWG are refused with that message. The text is read in the code page of `$DWGCODEPAGE` up to R2004 and as UTF-8 from R2007 on.
- **Entities**: POINT; LINE; LWPOLYLINE and POLYLINE with bulges (arcs) densified; CIRCLE, ARC and ELLIPSE densified to at most 0.5 % deviation of the radius; TEXT and MTEXT as points; INSERT as a point with the block name. Not read: SPLINE, HATCH, DIMENSION, 3DFACE, SOLID, and entities inside block definitions (blocks are not exploded). The reader logs how many it skipped of each.
- **Feature classes by kind**: `points`, `lines`, `polygons` (closed polylines and circles: in CAD a closed outline is usually an area, a parcel or a building), `texts` and `inserts`. Fields: `layer`, `color` (the ACI number), `linetype` and `handle` of every entity; `text`, `height` and `rotation` of texts; `block`, `rotation`, `scale_x`, `scale_y` and one field per attribute tag (ATTRIB) of inserts.
- **No srs**: DXF has none. The connection string carries `srs=<code>`, and Read Features with Source File gets *File srs* (Advanced) for files without one; DXF without it has no srs, as a shape file without `.prj`.
- **Writing**: ASCII DXF **R2000** (AC1015), the oldest version that AutoCAD, BricsCAD, LibreCAD and QGIS all open without complaint, with the HEADER, TABLES (layers, linetype CONTINUOUS), BLOCKS (model and paper space), ENTITIES and OBJECTS (root dictionary) sections and handles that R2000 requires. Points become POINT, lines LWPOLYLINE, polygons one closed LWPOLYLINE per ring. The layer comes from the field `layer` if there is one, otherwise from the name of the feature class, and the color from `color`. Other fields are not written: a CAD entity has no attributes.
- Text is written as UTF-8 with `$DWGCODEPAGE` ANSI_1252, and characters outside it as `\U+XXXX`, as AutoCAD does.

### Pipe: credentials and file sources

- The gView Datasource credential gets the types **WFS** (URL, version, authentication), **KML** (a `.kml` or `.kmz` file or a folder of them) and **DXF** (a file or a folder, with *srs*).
- The extension table of ADR 0010 grows by `.kml` and `.kmz` (read and write) and `.dxf` (read and write). `.gml` and `.xml` are read also without an `.xsd`; written GML stays a ZIP with `.gml` and `.xsd`, so other tools find the schema.
- Read Features gets *File srs* (Advanced), shown for Source File: the srs of files that carry none (DXF, shape files without `.prj`).

## Considered options

- **OGR (GDAL) for KML, DXF and GML**: it reads them all and more, but needs native libraries in every installation and on every platform of the Docker images, and its DXF writer is limited as well. The roadmap chose lean datasets of gView.
- **netDxf** for DXF: complete, but a large library for the few entities that geodata uses, and its licence and maintenance are outside gView. An ASCII reader and an R2000 writer are a few hundred lines each.
- **Fixing the old GML dataset**: it builds on `XmlDocument` and on GML 2 throughout. Streaming and GML 3.2 change every class, so a rewrite costs no more and drops the old XSD classes.
- **One feature class per KML folder or DXF layer**: it would mirror the structure of the file, but a folder or layer mixes kinds of geometry, and gView feature classes have one. Folder and layer are fields, so Filter or Switch separate them.
- **Client-side filtering of WFS where clauses that FES can't express**: convenient, but it hides a full download behind a filter. It fails instead, and the user filters after Read with Filter.
- **WFS-T to write**: few servers allow it, each with its own rules, and gView writes to databases and files.

## Consequences

- KML, KMZ, DXF and GML (2 to 3.2) can be read and written in Carto, the DataExplorer, the server and Pipe without GDAL; WFS 2.0 servers can be read completely.
- The GML dataset reads files of any size with the same memory, and a `.gml` without `.xsd`.
- The WFS client moves out of the WMS dataset. Stored maps with WFS layers keep working through the WMS dataset, which uses the new client.
- The OGR explorer objects for KML and DXF are gone; OGR datasets in stored maps still open where GDAL is installed.
- Tests on small files in each format: GML 2, 3.1 and 3.2, with and without `.xsd`; KML with folders, ExtendedData and mixed MultiGeometry; KMZ; DXF R12 and R2018 with bulges, circles, texts and inserts. Round trips Write → Read for GML, KML and DXF, and WFS paging against a fake server.
- The GIS page of the gview-pipe docs (en and de) gets the new credential types, the extension table and a recipe: Email Trigger (DXF from a surveyor) → Read Features (Source File, *File srs* 31256) → Validate Geometry → Write Features (PostGIS).

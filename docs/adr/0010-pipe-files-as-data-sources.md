---
status: accepted
---

# Pipe: files as data sources of Read, Write and Copy

## Context

Read Features, Write Features and Copy Feature Class reach geodata only through a **gView Datasource** credential: a database, or a path on the Pipe server for shape files, GeoPackage and SQLite FDB. In practice much geodata comes as a file *during* a run: a zipped shape file in a mail (Email Trigger), a GeoPackage from an SFTP server or an Azure container, a GeoJSON from an API (HTTP Request), an upload in a form of the user portal. And many results should leave as a file: an extract for a contractor, a GeoPackage for QGIS users, the answer of a portal run. Today that needs Write File into a released folder, a credential that points to the same folder, and cleaning up afterwards: three nodes, a fixed path that two runs can share, and a credential per folder.

FME reads and writes files as readers and writers of a format; a format conversion (shape to GeoPackage) is its most common job. This is step 4 of the roadmap toward FME (gview-pipe ADR 0050 is step 1, ADR 0009 step 2, gview-pipe ADR 0051 step 3).

Pipe carries files as **attachments** of items (`item.binary`, e.g. `data`), and every file node already speaks them.

## Decisions

### Source and target: Credential or File

- Read Features, Write Features and Copy Feature Class (source and target each) get a choice **Source** (**Target** for writing): **Credential**, as today and the default, or **File**. Stored workflows keep working unchanged.
- **Read from a file** reads the attachment *Attachment* (`data` by default) of every input item, one after the other; the output is the same as from a credential (features, record set, count, distinct values). An item without that attachment fails by the error setting of the node.
- **Copy from a file** takes the attachment of its input item in the same way, so `Email Trigger → Copy Feature Class (File → Credential)` loads a mailed shape file into PostGIS.
- **Write to a file** and **Copy to a file** make a **new file** and attach it to their output item, under *File name* (e.g. `lines.gpkg`, expressions allowed) and the attachment `data`, next to `{ featureClass, written, failed }`. The next node mails, uploads or offers it. A file target always starts empty: Insert is the only mode, Update, Upsert, Delete and Update where need a credential.
- `Copy Feature Class (File → File)` is a format conversion: a zipped shape file in, a GeoPackage out.

### Formats by extension

The format comes from the extension of the attachment's file name, or from *Format* when the name doesn't tell (Advanced, default *Auto*). Step 4 uses the dataset plugins gView already has:

| Extension | gView dataset | Read | Write |
|---|---|---|---|
| `.gpkg` | GeoPackage | yes | yes |
| `.fdb` | gView FDB (SQLite) | yes | yes |
| `.zip` with `.shp` | Shape files (all `.shp` of the archive) | yes | yes, as a ZIP |
| `.geojson`, `.json` | GeoJSON | yes | no |
| `.gml`, `.xml` | GML (the present gView dataset) | yes, with its `.xsd` (a ZIP of both) | yes, as a ZIP with `.gml` and `.xsd` |

- A ZIP is unpacked first. With `.shp` files it is a shape folder whose feature classes are the shape files; with exactly one `.gpkg`, `.fdb`, `.geojson` or `.gml` it is that file. A ZIP of anything else fails and names what it found.
- Writing shape files makes a ZIP with `.shp`, `.shx`, `.dbf` and `.prj` of the feature class, because a shape file is never one file. GML likewise: the gView dataset reads a `.gml` only with its schema `.xsd` next to it, so both go into a ZIP, and a lone `.gml` fails with that hint.
- The GeoJSON dataset of gView has text fields only (and doesn't count): a Copy from GeoJSON makes text fields. Features taken as items from the JSON itself keep their numbers through Write.
- KML/KMZ and DXF join the table with their own gView datasets in step 6, and GML gets the rewrite of step 6; the table is the one place to add them.

### Feature class and schema

- *Feature class* may stay **empty** for a file with one feature class (GeoJSON, one shape file, a GeoPackage with one table): then it is that one. With several, the error lists them. The suggestions of the field come from the credential only; a file is not there while the workflow is edited.
- Write creates the feature class of the new file from the items: the geometry type of the first geometry, the `srs` of the items, and one field per property. With a record set the types come from its `fields`; with items they are guessed from the first 1,000 (whole numbers as integer or big integer, other numbers as double, `true`/`false` as boolean, the rest as text of the longest length seen). *Schema* (Advanced) takes a schema as the Describe operation of Feature Class gives it and wins over the guess, e.g. to keep a field `text` that only holds digits. Copy takes the schema of its source, as it does now.

### Temp files of the node

- gView opens datasets by path, so the plugin writes the attachment into a folder of its own, `<temp>/gview-pipe-gis/<execution>/<guid>`, and opens it there. The node deletes the folder when it ends, also when it fails. Folders older than a day are deleted when the plugin starts, for runs that a stopped service left behind.
- `<temp>` is the temp folder of the system. The Abstraction has no temp folder of the run yet; when it gets one with its own versioning (step 7), the plugin moves there.
- Read with *Output* **Record set (read on demand)** is not offered for a file, because the file is gone when the node ends; **Record set** (read now) is.
- ZIPs are unpacked only into that folder: entries with `..` or absolute paths are refused, and an archive that unpacks to more than 4 GB or 10,000 entries fails, against archives made to fill the disk.

### More datasets for the credential

- The gView Datasource credential gets the types **GeoJSON** (a file path or a URL, read only, always EPSG:4326) and **GML** (a GML file with its `.xsd`, or a folder of them; the GML *dataset* plugin, because its database opens folders only), the two file datasets of gView it doesn't offer yet. **WFS**, **KML** and **DXF** follow in step 6 with their datasets.

## Considered options

- **Separate nodes Read File Features and Write File Features**: clear, but every option of Read and Write (filters, record sets, field mapping, error output) twice, and Copy would need a third. A choice of source is one more field.
- **A credential pointing to a released folder (FileRoots) and Write File in front**: works today, but needs a fixed path that parallel runs share, a cleanup, and a credential per folder; it stays possible for files that should stay on the server.
- **Read the attachment from memory without temp files**: the gView datasets open files by path (SQLite, shape), so a file on disk is unavoidable; only GeoJSON could do without, which isn't worth a second way.
- **Writing into an attached file (e.g. a template GeoPackage, several feature classes into one file)**: useful, but an attachment changed in place breaks the history of the item that brought it. It can come later as a mode *Add to the attached file*; until then several files go into one ZIP with Compression.
- **OGR for all formats**: gView has an OGR dataset that reads KML, DXF and more, but it needs the native GDAL libraries in every installation, and the roadmap decided for lean gView datasets (step 6).

## Consequences

- A workflow can take geodata from a mail, an upload, SFTP, a blob container or an API and give it back as a file, without a folder on the server and without a credential.
- The parameters of Read Features, Write Features and Copy Feature Class grow by *Source*/*Target*, *Attachment*, *Format*, *File name* and *Schema*, shown only for a file (gview-pipe ADR 0043). The node versions stay: new fields have defaults that behave as before.
- The plugin gets a temp folder, the extension table, the schema guess and the ZIP handling, each with tests on small files in the test project (a shape ZIP, a GeoPackage, a GeoJSON, a GML).
- Examples of the three nodes and the GIS page of the gview-pipe docs (en and de) with a recipe that needs no data source: Read File of a GeoJSON → Copy Feature Class (File → File, GeoPackage) → Write File. It is no seeded sample of gview-pipe, because those run in its tests without the GIS plugin.

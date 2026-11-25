# Change Log

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](http://keepachangelog.com/)
and this project adheres to [Semantic Versioning](http://semver.org/).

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


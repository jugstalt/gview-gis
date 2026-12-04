---
status: accepted
---

# Pipe: raster values and heights

Vector data often needs a value from a raster: the terrain height of a shaft or a hydrant, the height profile of a planned pipe (where does it climb, where is its lowest point), the share of forest or sealed ground in a parcel from a land cover raster, the noise level at a building. FME has the PointOnRasterValueExtractor, the RasterCellValueStatisticsCalculator and the SurfaceDraper. This is step 10 of the roadmap toward FME (step 9 is ADR 0014), with low priority: the roadmap set the rasters to read through RasterNet.Core, which gView already uses.

What exists:

- `gView.DataSources.RasterNet` (RasterNet.Core) opens GeoTIFF (also Cloud Optimized GeoTIFF over HTTP with range requests), ArcInfo binary and ASCII grids, ESRI .hdr, XYZ, SRTM .hgt and images with world files. Its raster class answers Identify with the cell under a point (nearest cell, no interpolation), handles no-data values and projects the point from the map's srs into the raster's srs.
- RasterNet.Core reads windows of cells of a band (`Raster.Read<T>(band, level, window, …)`); it has no mosaic of several files and no VRT. A DEM is usually delivered in tiles, e.g. 1 km × 1 km GeoTIFFs.
- The Pipe items are 2D (ADR 0009): GeoJSON, WKB and Write Features carry no Z coordinates.

## Decisions

### The raster

- New credential type **Raster**: *Path*, either a raster file, a **folder of tiles** (all rasters in it, *Pattern* e.g. `*.tif`, subfolders included) or the URL of a Cloud Optimized GeoTIFF. *Srs* for rasters that don't say theirs (no GeoTIFF keys, no `.prj`). *Band* (default 1) and *No data* (overrides the value of the file, e.g. `-9999` for grids that don't declare it).
- A folder of tiles is one raster to the node: the plugin reads the extents of the tiles from their headers once and keeps an index per credential in memory, renewed when a file's size or time changes. A point is read from the tile it falls in; at a seam between tiles, interpolation takes its cells from the neighbours. Tiles must share srs and cell size; a tile that doesn't is skipped with a warning naming it.
- As with Read Features (ADR 0010), *Source* can also be **File**: a raster that travels with the items, e.g. an uploaded GeoTIFF.
- The plugin uses RasterNet.Core through the project `gView.DataSources.RasterNet`, so it reads the same files with the same version as gView. Opened rasters are kept for the run and closed at its end.

### Raster Value

New node **Raster Value** (category GIS), *Operation*:

- **Value at point** (default): the value under each point, into *Property* (default `value`), e.g. `height`. A multipoint gets an array. For a line or polygon it is the value at its point on surface, so a parcel gets the height of its middle without a Geometry node in front.
- **Line profile**: the line is sampled every *Step* (default: the cell size of the raster) and at its vertices. The item gets `min`, `max`, `mean`, `start`, `end`, `ascent` and `descent` (the sums of the rises and falls along the line) under *Property* as an object, e.g. `height.max`. *Profile* adds the samples: **None** (default), **Array** (`profile`: `[[distance, value], …]`, e.g. for a chart in a report) or **Items** (one point item per sample with `distance` and the value, e.g. to find the lowest points of a pipe with Sort and Limit).
- **Zonal statistics**: for each polygon the cells whose centre lies inside: `count`, `min`, `max`, `mean`, `sum` and `nodata` (cells without a value), under *Property* as an object. *Classes* (on for land cover and other class rasters) adds `classes`: count and share per value, e.g. `{ "1": { "count": 812, "share": 0.43 }, … }`. *Max cells* (Advanced, default 10,000,000 per polygon) fails before reading, so a polygon over a whole country doesn't read a national DEM.
- *Interpolation*: **Bilinear** (default for Value at point and Line profile: heights between the cell centres) or **Nearest** (the cell itself, as gView's Identify; right for class rasters). Zonal statistics always counts whole cells.
- No data gives `null`, never the no-data number; statistics skip it and count it in `nodata`. A point outside the raster is `null` too, with a count in the log; the item isn't dropped.
- Items in another srs than the raster are projected point by point into the raster's srs with gView's projection, as Reproject does. *Step* and the `distance` of a profile are in units of the item's srs, so a profile needs a projected srs, as Buffer does.
- Items and record sets; the node streams, feature by feature, like Geometry: nothing of the input is held in memory, only the cells read (RasterNet's block cache).

### Not now

- **Draping onto the terrain as Z coordinates** (a 3D line from a 2D line and a DEM): Pipe items have no Z, and adding it touches GeoJSON, WKB, Write Features and every geometry node. The profile gives the heights; Z waits until 3D data is a need of its own.
- **Raster operations** (resampling, clipping, mosaicking, contour lines, slope, hillshade, raster algebra) and writing rasters: they belong in RasterNet and gView first, and they are a product of their own, not a vector node.
- A mosaic as an index stored on disk or in a gView raster catalog: the in-memory index of a folder is enough for the thousands of tiles of a state DEM; reading their headers takes seconds once per credential.

## Considered options

- **Through gView's `IGridIdentify`** (the raster dataset and its Identify): no new code for reading, but nearest cell only, one call per point with a display, no windows for profiles and statistics, and no folder of tiles.
- **GDAL**: every format there is, but a native dependency that ADR 0001 keeps optional, and the plugin would differ from what gView renders with RasterNet.
- **A height only from gView Server** (an Identify over HTTP, like Render Map in ADR 0013): no files on the Pipe machine, but one request per point; a profile of a 10 km pipe at 1 m steps would be 10,000 requests.
- **Separate nodes** for point values, profiles and statistics: clearer in the canvas, but they share the raster, the credential, the band, the no-data handling and the projection; one node with an operation is how Geometry and Spatial Aggregate work too.

## Consequences

- Credential type Raster (file, folder of tiles or COG URL), the node Raster Value with Value at point, Line profile and Zonal statistics, *Source* Credential or File.
- `gView.Pipe.Plugins.Gis` references `gView.DataSources.RasterNet`; no new library.
- Tests with small ASCII grids written in the test (RasterNet reads them but writes no GeoTIFF; the GeoTIFF reader itself is tested in RasterNet): a slope for bilinear values and profiles, a class raster for zonal statistics, two tiles with a seam, no data, a point outside, another srs.
- Docs (en and de) on the GIS page: the credential, the three operations with an example each, and recipes: heights of shafts (Read Features → Raster Value → Write Features), the profile of a planned pipe, the share of sealed ground per parcel.

## Notes from the implementation

- The tiles of a folder are one grid: its origin is the upper left corner of all tiles, its cell size theirs. A cell of that grid is read from the tile its centre falls in, so tiles needn't be aligned to each other to the last digit. Tiles must be north-up; a single raster may be rotated, except for Zonal statistics.
- When the folder has tiles of different srs or cell size, the ones most tiles share win; the others are left out and named in the warning. Files that can't be read are left out the same way.
- Bilinear interpolation weights only the four cells that have a value; the point itself is no data only when the cell under it is. At the edge of a raster the cells outside don't count.
- Zonal statistics finds the cells by scan lines over all rings (even-odd), so holes and multipolygons need no extra step. Cells outside the raster, or in a folder where no tile lies, aren't counted, not even as `nodata`. *Classes* stops at 10,000 different values per polygon: it's meant for class rasters.
- The samples of a profile are at multiples of *Step* from the start of the line and at every vertex; a multiline continues the distance from part to part. `mean` is the mean of the samples. With *Profile* Items the line itself isn't in the output, only its samples.
- Cells are read in chunks of 256 × 256 per tile; a run keeps the last 64 chunks, and the tiles it opened stay open until the node ends.
- Projecting a multipoint through gView failed because gView writes the points of a multipoint into WKB without their own header. The plugin writes multipoints as standard WKB now, which fixes Reproject of multipoints too.

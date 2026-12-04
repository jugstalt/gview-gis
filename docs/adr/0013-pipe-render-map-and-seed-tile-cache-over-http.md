---
status: accepted
---

# Pipe: Render Map and Seed Tile Cache through gView Server over HTTP

After data maintenance comes publishing: a map of the changed parcels for a report or a mail, and tile caches that show the new state. FME does this with renderers and tile writers of its own; gView already has both in gView Server, with the map services, their symbology and their caches as the users see them. This is step 8 of the roadmap toward FME (step 7 is gview-pipe ADR 0052). The roadmap decided that Pipe talks to gView Server over HTTP, through a credential, and doesn't render in its own process: the map services, their data connections and the cache folders live on the server, and a second rendering of the same map in Pipe would differ from it in fonts, symbols and data access.

What gView Server offers today:

- **Maps**: the GeoJSON service `geojsonservice/v1/services/{service}/map` (`GetMapRequest`): layers, bbox, CRS, width, height, dpi, format (PNG, JPEG and the other raster formats of the graphics engine), `LayerDefs` (an extra filter per layer) and `Highlight` (object ids per layer, drawn on top). The response is the image, base64 or a URL. No PDF anywhere in gView.
- **Tokens**: `geojsonservice/v1/token` gives a JWT for a client id and secret (`Jwt:MaxExpireMinutes`, 60 by default). The server reads the user from `HttpContext.User` for all its endpoints.
- **Tile caches**: the tile service interpreter (`MapRequest/ED770739-…/{service}`, as `gView.Cmd.RenderTileCache` uses it) renders a tile on request with `tile:render/…` and writes it into the cache folder; `init/…` writes the configuration of a cache. An existing tile or compact bundle is always delivered, never rendered again. There is **no command to drop tiles**, and the interpreter needs no access type (`RequiredAccessTypes` is `None`): whoever may see the service may fill its cache.

## Decisions

### The credential gView Server

- New credential type in the Pipe plugin: **gView Server** with *URL* (e.g. `https://maps.example.com/gview-server`), *Client id* and *Client secret* (a `secret:` reference is allowed, as everywhere in Pipe). Optional: *Timeout* in seconds (default 300, rendering a cache bundle takes long).
- The plugin gets a token at the first request and keeps it per credential until a minute before it expires; a 401 gets one new token and one retry. Every request sends `Authorization: Bearer …`.
- Pipe has no test button for credentials; the first run shows a wrong URL or secret in the error of the node.
- `gView.Server.Clients` gets a new `GViewServerClient` with bearer tokens and the calls for services, map, tile service metadata and tile requests (invalidation included). Node and credential talk to an interface `IGisServerConnector`, so tests use a fake server; the connector keeps one client per URL, client id and secret.

### Render Map

New node **Render Map** (category GIS), parameters:

- *Credential* (gView Server) and *Service*, e.g. `folder/parcels`; *Layers* (ids, empty: as the service shows them).
- *Extent*: **Per item** (default: each item's geometry fills the map, e.g. one page per parcel), **All items** (their common extent) or **Fixed box** (*Bbox*, in *Srs*). *Margin* in percent around the geometries (default 10); a point gets *Point scale* (default 1:1,000). The box is stretched to the aspect of the image.
- *Srs*: the CRS of the map (default: the `srs` of the items; items without one fail). Items in another srs are projected to it like Reproject does.
- *Width*, *Height* in pixels (default 1,200 × 800), *Dpi* (default 96), *Format* `png`, `jpg` or `pdf`, *Transparent* (PNG only).
- *Highlight*: **None**, **Geometries** (default: the geometries of the items, drawn on top in a fixed highlight style) or **Object ids** (*Highlight layer* and *Object id*, an expression per item such as `{{ $json.id }}`; the existing `Highlight` of the server). *Layer filters* (Advanced): a `LayerDefs` where clause per layer, one per line as `layer id=clause`, e.g. to show only one district.
- Output: the item (with All items and Fixed box: one new item with `count` and `fileName`) plus the binary property *Binary property* (default `map`), with a file name from *File name* without extension (`{{ }}` allowed, default `map-1`, `map-2` …), so Send Mail, Write File or the attachments of a run take it.

Highlighting geometries is new on the server: `GetMapRequest` gets `HighlightFeatures`, a GeoJSON FeatureCollection in the CRS of the request, drawn on top of the layers (graphics container) with the same symbols as `Highlight`. At most 1,000 features and 100,000 vertices per request (a 413 otherwise); a vertex limit says more about the rendering cost than a size in bytes. The node checks the limits before it sends. Object ids stay for maps whose features exist on the server.

PDF is made in the plugin, not on the server: the node asks for JPEG and writes a one-page PDF around it, the image as `DCTDecode` and an optional *Title* in Helvetica above it (standard font, WinAnsi, so German umlauts work), page size from the size of the JPEG (read from its frame header, the server may shrink a map to its limits) and *Dpi*. A lean writer of its own, about one class, as with DXF in ADR 0012. No PDF library.

### Seed Tile Cache

New node **Seed Tile Cache** (category GIS), parameters:

- *Credential* and *Service*. The node reads the tile service metadata of the service (scales, EPSG codes, extents, formats) and fails with the list when a value doesn't fit.
- *Srs* (default: the first of the cache), *Orientation* `ul` or `ll` (default `ul`), *Cache format* `compact` or `explicit` (default `compact`), *Image format* `png` or `jpg` (default as the service).
- *Scales*: all (default) or a range *Min scale* … *Max scale* (e.g. 1:500 … 1:10,000).
- *Area*: **Items** (default: the tiles the geometries of the items touch, plus *Margin* in tiles, default 1; geometries in another srs are projected to the cache srs), **Bbox** of the parameters or **Whole cache** (the extent of the metadata, with a warning in the node output about the tile count).
- *Action*:
  - **Render missing** renders only tiles that aren't there (`tile:render`, what the command line tool does).
  - **Refresh** (default) drops the tiles and renders them again. That is what maintenance needs: after an edit the old tiles are wrong.
  - **Invalidate only** drops them; the server renders them again on the next request, if the service has *render tiles on the fly*.
- *Parallel requests* (default 2), *Max tiles* (default 100,000): more fails before the first request, so a wrong bbox or a world-wide item doesn't keep a server busy for days.
- Output: one item with `tiles`, `rendered` (bundles or tiles, `renderedUnit`), `invalidated`, `busy`, `failed`, `scales` and `seconds`. A failed request fails the node with the first error; the others go on first, so one bad bundle doesn't leave the rest undone.

The tiles an item touches: per scale, the tile rows and columns of the item's envelope widened by the margin, then only the tiles that the geometry intersects (SpatialNET, with the tile widened by the margin as rectangle), with the grid formulas of gView Server (`Grid`: rows counted by the tile width, geographic srs in degrees of a sphere of 6,378,137 m). Compact caches work in bundles (128 × 128 tiles): the node collects the bundles that the tiles fall into and sends one request per bundle. *Render missing* limits it to the tiles touched (`BoundingTiles`, as `TileRenderer` does); *Refresh* invalidates the bundle and renders all of it, because the whole bundle was dropped. A busy bundle is not rendered again. Explicit tiles are invalidated in runs of neighbouring columns and rendered one by one.

### Invalidating tiles is new on the server

- The tile service interpreter gets the command `invalidate/{compact|explicit}/{ul|ll}/{epsg}/{scale}/{row}/{col}.{format}`, and a form with a range of rows and columns (`…/{scale}/{row0}-{row1}/{col0}-{col1}.{format}`) so a large area is not one request per tile. Explicit tiles are deleted; for compact caches the bundle and its `.done`/`.calc` markers are deleted (a bundle is the smallest unit). A bundle that is being rendered (`.calc`) is reported as busy, not deleted.
- Invalidating needs a new access type **TileCache** (32, also for folders) on the service; rendering after it is an ordinary `tile:render`. Viewing and filling missing tiles stay as they are (no access type), so existing clients and the command line tool keep working. The access type is set in the admin UI of the server like Map and Query. A service without access rules checks no access types at all, so `invalidate` refuses anonymous requests itself.
- `gView.Cmd.RenderTileCache` gets `-action render|refresh|invalidate` (one invalidate request per scale for the bbox) and `-user`/`-password` for the login it already had; it keeps its own connection, not the new client.

### Pipe side

- Both nodes are in `gView.Pipe.Plugins.Gis`, with examples. The flow "Refresh the tiles of edited parcels" (Compare Datasets → Changed and Added → Seed Tile Cache) is described in the docs rather than shipped as a sample workflow: the samples of gview-pipe run without the GIS plugin and a server.
- No HTTP to the server outside the connector; the token and the secret are never logged or written into the output.

## Considered options

- **Rendering in the Pipe process** with the gView libraries and the map definition (`.mxl`): no server needed, but fonts, symbols, data connections and cache folders would have to be on the Pipe machine too, and a map would look different from the published one. The roadmap rejected it.
- **WMS GetMap** instead of the GeoJSON service: standard, but no highlight, no extra filter and no token of gView; it would need extensions anyway.
- **PDF on the server** (a PDF output of the map service): useful for other clients too, but gView has no PDF writer and the server would need a library or the writer. A one-page PDF around a JPEG is small; it can move to the server later.
- **Invalidating by deleting files** in the cache folder, through a share: works only when Pipe can reach the server's disk, bypasses the server's rights and breaks compact bundles that are being written.
- **Highlight only by object ids**: features made in Pipe (Buffer, Spatial Join, Compare Datasets) have none on the server.
- **One request per tile** for invalidation: a city at 1:500 has hundreds of thousands of tiles; ranges and bundles keep it to a few requests.

## Consequences

- gView Server: `GetMapRequest.HighlightFeatures` with its limits, the tile service command `invalidate` with ranges, the access type `TileCache` and its place in the admin UI, `GViewServerClient` with bearer tokens. Tests on the server for the highlight limits and which requests need the access type; deleting files of a cache is not tested on the server, it needs a map server with a cache folder.
- Pipe plugin: credential gView Server, `IGisServerConnector`, the nodes Render Map and Seed Tile Cache with a one-page PDF writer, examples. Tests against a fake connector (tiles of a geometry per scale against `Grid`, bundles, runs, limits, the requests per action, a busy bundle, PDF structure). No test against an in-process gView Server yet.
- `gView.Cmd.RenderTileCache`: `-action`, also fixed: a bbox inside the cache extent was refused and one outside accepted.
- Docs (gview-pipe, en and de): the credential and both nodes on the gView GIS page, the access type TileCache for administrators of gView Server. gView docs: the new access type and the GeoJSON service parameter.
- An existing server without these changes still works for Render Map without geometry highlight and for Seed Tile Cache with *Render missing*; the node says which server version the other choices need when the server refuses them.

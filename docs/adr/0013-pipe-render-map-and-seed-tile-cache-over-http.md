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
- A test button of the credential gets a token and lists the services the client sees (`services`).
- `gView.Server.Clients` (`MapServerClient`) gets bearer tokens and the calls for map, metadata, tile requests and invalidation, so `gView.Cmd.RenderTileCache` can use them too. Node and credential talk to an interface `IGisServerConnector`, so tests use a fake server.

### Render Map

New node **Render Map** (category GIS), parameters:

- *Credential* (gView Server) and *Service*, e.g. `folder/parcels`; *Layers* (ids or names, empty: as the service shows them).
- *Mode*: **One map per item** (default: each item's geometry fills the map, e.g. one page per parcel), **One map for all items** (their common extent) or **Fixed extent** (*Bbox* and *Srs*). *Margin* in percent around the geometries (default 10); a point gets *Scale* (default 1:1,000).
- *Srs*: the CRS of the map (default: the `srs` of the items; items without one fail). Items in another srs are projected to it like Reproject does.
- *Width*, *Height* in pixels (default 1,200 × 800), *Dpi* (default 96), *Format* `png`, `jpg` or `pdf`, *Transparent* (PNG only).
- *Highlight*: **None**, **Geometries** (default: the geometries of the items, drawn on top in a fixed highlight style) or **Object ids** (*Layer* and *Id field* of the items, the existing `Highlight` of the server). *Filter* (Advanced): a `LayerDefs` where clause per layer, e.g. to show only one district.
- Output: the item (with One map for all items: one new item with the count) plus the binary property *Binary property* (default `map`), with a file name from *File name* (`{{ }}` allowed, default `map-{index}.{format}`), so Send Mail, Write File or the attachments of a run take it.

Highlighting geometries is new on the server: `GetMapRequest` gets `HighlightFeatures`, a GeoJSON FeatureCollection in the CRS of the request, drawn on top with the same symbols as `Highlight`. At most 1,000 features and 1 MB per request (a 413 otherwise); the node checks the limit before it sends. Object ids stay for maps whose features exist on the server.

PDF is made in the plugin, not on the server: the node asks for JPEG (with *Dpi* × the page size) and writes a one-page PDF around it, the image as `DCTDecode` and an optional *Title* in Helvetica (standard font, WinAnsi, so German umlauts work), page size from *Width*, *Height* and *Dpi*. A lean writer of its own, about one class, as with DXF in ADR 0012. No PDF library.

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
- Output: one item with `tiles`, `rendered`, `invalidated`, `failed`, `scales` and `seconds`. The first errors (at most 20) go into `errors`; *On error* of the node decides whether failed tiles fail the node.

The tiles an item touches: per scale, the tile rows and columns of the item's envelope, then for lines and polygons only the tiles that the geometry intersects (SpatialNET, with the tile as rectangle). Compact caches work in bundles (128 × 128 tiles): the node collects the bundles that the tiles fall into and sends one request per bundle, as `TileRenderer` does with `BoundingTiles`.

### Invalidating tiles is new on the server

- The tile service interpreter gets the command `invalidate/{compact|explicit}/{ul|ll}/{epsg}/{scale}/{row}/{col}.{format}`, and a form with a range of rows and columns (`…/{scale}/{row0}-{row1}/{col0}-{col1}.{format}`) so a large area is not one request per tile. Explicit tiles are deleted; for compact caches the bundle and its `.done`/`.calc` markers are deleted (a bundle is the smallest unit). A bundle that is being rendered (`.calc`) is reported as busy, not deleted.
- Invalidating, and `tile:render` with *Refresh*, needs a new access type **TileCache** (32) on the service. Viewing and filling missing tiles stay as they are (no access type), so existing clients and the command line tool keep working. The access type is set in the admin UI of the server like Map and Query.
- `gView.Cmd.RenderTileCache` gets `-refresh` and `-invalidate` with the same commands.

### Pipe side

- Both nodes are in `gView.Pipe.Plugins.Gis`, with examples and a sample workflow ("Refresh the tiles of edited parcels": Compare Datasets → Changed and Added → Seed Tile Cache).
- No HTTP to the server outside the connector; the token and the secret are never logged or written into the output.

## Considered options

- **Rendering in the Pipe process** with the gView libraries and the map definition (`.mxl`): no server needed, but fonts, symbols, data connections and cache folders would have to be on the Pipe machine too, and a map would look different from the published one. The roadmap rejected it.
- **WMS GetMap** instead of the GeoJSON service: standard, but no highlight, no extra filter and no token of gView; it would need extensions anyway.
- **PDF on the server** (a PDF output of the map service): useful for other clients too, but gView has no PDF writer and the server would need a library or the writer. A one-page PDF around a JPEG is small; it can move to the server later.
- **Invalidating by deleting files** in the cache folder, through a share: works only when Pipe can reach the server's disk, bypasses the server's rights and breaks compact bundles that are being written.
- **Highlight only by object ids**: features made in Pipe (Buffer, Spatial Join, Compare Datasets) have none on the server.
- **One request per tile** for invalidation: a city at 1:500 has hundreds of thousands of tiles; ranges and bundles keep it to a few requests.

## Consequences

- gView Server: `GetMapRequest.HighlightFeatures` with its limits, the tile service command `invalidate` with ranges, the access type `TileCache` and its place in the admin UI, `MapServerClient` with bearer tokens. Tests on the server for highlight, invalidate (explicit, compact, busy bundle) and the access check.
- Pipe plugin: credential gView Server, `IGisServerConnector`, the nodes Render Map and Seed Tile Cache with a one-page PDF writer, examples, a sample workflow. Tests against a fake connector (tiles of a geometry per scale, bundles, limits, PDF structure) and one test against an in-process gView Server for the token and a map.
- `gView.Cmd.RenderTileCache`: `-refresh`, `-invalidate`, a token.
- Docs (gview-pipe, en and de): the credential and both nodes on the gView GIS page, the access type TileCache for administrators of gView Server. gView docs: the new access type and the GeoJSON service parameter.
- An existing server without these changes still works for Render Map without geometry highlight and for Seed Tile Cache with *Render missing*; the node says which server version the other choices need when the server refuses them.

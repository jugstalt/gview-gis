var gViewLeaflet = new function () {
    this.maps = {};
    this.layers = {};

    this.createInteractiveLayer = function (layer) {
        return {
            ...this.createLayer(layer),
            interactive: layer.isInteractive,
            bubblingMouseEvents: layer.isBubblingMouseEvents
        };
    };

    this.createLayer = function (obj) {
        return {
            id: obj.id,
            pane: obj.pane,
            attribution: obj.attribution
        };
    };

    this.addLayer = function (mapId, layer, layerId) {
        layer.id = layerId;
        this.layers[mapId].push(layer);
        layer.addTo(this.maps[mapId]);
    };

    // removes properties that can cause circular references
    this.cleanupEventArgsForSerialization = function (eventArgs) {
        const propertiesToRemove = [
            "target",
            "sourceTarget",
            "propagatedFrom",
            "originalEvent",
            "tooltip",
            "popup"
        ];

        const copy = {};

        for (let key in eventArgs) {
            if (!propertiesToRemove.includes(key) && eventArgs.hasOwnProperty(key)) {
                copy[key] = eventArgs[key];
            }
        }

        // the modifier keys of mouse events (originalEvent itself can't be serialized)
        const original = eventArgs.originalEvent;
        if (original && typeof original.ctrlKey === "boolean") {
            copy.ctrlKey = original.ctrlKey || original.metaKey === true;
            copy.shiftKey = original.shiftKey === true;
        }

        return copy;
    };

    this.mapEvents = function (mapElement, objectReference, eventHandlerDict) {
        for (let key in eventHandlerDict) {

            const handlerName = eventHandlerDict[key];

            mapElement.on(key, function (eventArgs) {
                objectReference.invokeMethodAsync(handlerName,
                    gViewLeaflet.cleanupEventArgsForSerialization(eventArgs));
            });
        }
    };

    this.connectMapEvents = function (map, objectReference) {
        this.connectInteractionEvents(map, objectReference);
        this.connectBBoxEvents(map);

        this.mapEvents(map, objectReference, {
            "zoomlevelschange": "NotifyZoomLevelsChange",
            "resize": "NotifyResize",
            "unload": "NotifyUnload",
            "viewreset": "NotifyViewReset",
            "load": "NotifyLoad",
            "zoomstart": "NotifyZoomStart",
            "movestart": "NotifyMoveStart",
            "zoom": "NotifyZoom",
            "move": "NotifyMove",
            "zoomend": "NotifyZoomEnd",
            "moveend": "NotifyMoveEnd",
            "mousemove": "NotifyMouseMove",
            "click": "NotifyMouseClick",
            "keypress": "NotifyKeyPress",
            "keydown": "NotifyKeyDown",
            "keyup": "NotifyKeyUp",
            "preclick": "NotifyPreClick",
            "bbox": "NotifyBBox"
        });
    };

    this.connectBBoxEvents = function (map) {

        let _enableBBoxToolHandling = function (map) {

            map.dragging.disable();
            map.boxZoom.disable();
            map.keyboard.disable();
            //this.touchEventHandlers.bindBoxEvents();
        };
        let _disableBBoxToolHandling = function (map) {
            map.dragging.enable();
            map.touchZoom.enable();
            map.doubleClickZoom.enable();
            map.scrollWheelZoom.enable();
            map.boxZoom.enable();
            map.keyboard.enable();
        };

        let toolBoxLayer;
        let bboxStartLatLng;

        let finishAndFireBbox = function () {
            if (bboxStartLatLng) {
                map.removeLayer(toolBoxLayer);

                _disableBBoxToolHandling(map);
                bboxStartLatLng = null;

                var eventArgs = {
                    northWest: toolBoxLayer.getBounds().getNorthWest(),
                    southEast: toolBoxLayer.getBounds().getSouthEast()
                };

                //console.log('bbox-args', eventArgs);

                map.fire('bbox', eventArgs);
            }
        }

        map.on('mousedown', function (e) {
            bboxStartLatLng = e.originalEvent.ctrlKey
                ? e.latlng
                : null;

            if (bboxStartLatLng) {
                _enableBBoxToolHandling(map);

                bboxStartLatLng = e.latlng;
                let bounds = L.latLngBounds(bboxStartLatLng, bboxStartLatLng);
                toolBoxLayer = L.rectangle(bounds, { color: '#ff7800', weight: 2 });
                map.addLayer(toolBoxLayer);
            }
        });
        map.on('mousemove', function (e) {
            if (bboxStartLatLng) {
                if (toolBoxLayer) {
                    let minLat = Math.min(bboxStartLatLng.lat, e.latlng.lat);
                    let maxLat = Math.max(bboxStartLatLng.lat, e.latlng.lat);
                    let minLng = Math.min(bboxStartLatLng.lng, e.latlng.lng);
                    let maxLng = Math.max(bboxStartLatLng.lng, e.latlng.lng);

                    toolBoxLayer.setBounds(
                        L.latLngBounds(
                            L.latLng(minLat, minLng),
                            L.latLng(maxLat, maxLng)
                        )
                    );
                }
            }
        });
        map.on('mouseup', function (e) {
            // Ctrl + click without dragging is a click with Ctrl (e.g. add to a selection), not a box: the box
            // handling swallows the browser's click, so it is fired here
            if (bboxStartLatLng && toolBoxLayer && e.containerPoint) {
                const start = map.latLngToContainerPoint(bboxStartLatLng);
                if (start.distanceTo(e.containerPoint) < 4) {
                    map.removeLayer(toolBoxLayer);
                    _disableBBoxToolHandling(map);
                    bboxStartLatLng = null;

                    // a click of the browser that may still follow must not count twice
                    const container = map.getContainer();
                    const swallow = function (ev) { ev.stopPropagation(); };
                    container.addEventListener('click', swallow, true);
                    setTimeout(function () { container.removeEventListener('click', swallow, true); }, 0);

                    map.fire('click', {
                        latlng: e.latlng,
                        layerPoint: e.layerPoint,
                        containerPoint: e.containerPoint,
                        originalEvent: e.originalEvent
                    });
                    return;
                }
            }
            finishAndFireBbox();
        });
        map.on('mouseout', function (e) {
            finishAndFireBbox();
        });
        map.on('keyup', function (e) {
            if (e.originalEvent.ctrlKey == false && bboxStartLatLng) {
                bboxStartLatLng = null;
                map.removeLayer(toolBoxLayer);
                _disableBBoxToolHandling(map);
            }
        });
    }

    this.connectLayerEvents = function (layer, objectReference) {
        this.mapEvents(layer, objectReference, {
            "add": "NotifyAdd",
            "remove": "NotifyRemove",
            "popupopen": "NotifyPopupOpen",
            "popupclose": "NotifyPopupClose",
            "tooltipopen": "NotifyTooltipOpen",
            "tooltipclose": "NotifyTooltipClose",
        });
    };

    this.connectInteractiveLayerEvents = function (interactiveLayer, objectReference) {
        this.connectLayerEvents(interactiveLayer, objectReference);
        this.connectInteractionEvents(interactiveLayer, objectReference);
    };

    this.connectMarkerEvents = function (marker, objectReference) {
        this.connectInteractiveLayerEvents(marker, objectReference);

        this.mapEvents(marker, objectReference, {
            "move": "NotifyMove",
            "dragstart": "NotifyDragStart",
            "movestart": "NotifyMoveStart",
            "drag": "NotifyDrag",
            "dragend": "NotifyDragEnd",
            "moveend": "NotifyMoveEnd",
        });
    };

    this.connectInteractionEvents = function (interactiveObject, objectReference) {
        this.mapEvents(interactiveObject, objectReference, {
            "click": "NotifyClick",
            "dblclick": "NotifyDblClick",
            "mousedown": "NotifyMouseDown",
            "mouseup": "NotifyMouseUp",
            "mouseover": "NotifyMouseOver",
            "mouseout": "NotifyMouseOut",
            "contextmenu": "NotifyContextMenu",
        });
    };

    this.resizeAllMaps = function () {
        for (var mapId in this.maps) {
            //console.log('refresh ' + mapId);
            if (this.maps[mapId]) {
                this.maps[mapId].invalidateSize();
            }
        }
    }
}();

window.gViewLeafletInterops = {
    create: function (map, crs, objectReference) {
        let mapOptions = {
            center: map.center,
            zoom: map.zoom,
            zoomControl: map.zoomControl,
            zoomDelta: 0.5,
            zoomSnap: 0,
            minZoom: map.minZoom ? map.minZoom : undefined,
            maxZoom: map.maxZoom ? map.maxZoom : undefined,
            maxBounds: map.maxBounds && map.maxBounds.item1 && map.maxBounds.item2 ? L.latLngBounds(map.maxBounds.item1, map.maxBounds.item2) : undefined,
            continuousWorld: map.continuousWorld,
            worldCopyJump: map.worldCopyJump,
            bounceAtZoomLimits: map.bounceAtZoomLimits
        }

        //console.log('crs', crs);
        if (crs) {
            let lCrs = new L.Proj.CRS('EPSG:' + crs.id, crs.proj4Parameters, {
                resolutions: crs.resolutions,
                origin: crs.origin
            });
            // clamp zoom to the defined resolutions (touch pinch may overshoot the limits while zooming)
            const crsScale = lCrs.scale.bind(lCrs), crsZoom = lCrs.zoom.bind(lCrs);
            const clampZoom = z => Math.max(0, Math.min(crs.resolutions.length - 1, z));
            lCrs.scale = z => crsScale(clampZoom(z));
            lCrs.zoom = s => clampZoom(crsZoom(s));
            mapOptions.crs = lCrs;
            // last valid zoom index: beyond it Proj4Leaflet has no resolution (NaN => map jumps to world)
            const lastZoom = crs.resolutions.length - 1;
            mapOptions.maxZoom = mapOptions.maxZoom ? Math.min(mapOptions.maxZoom, lastZoom) : lastZoom;
        }

        //console.log('mapOptions', mapOptions);
        let leafletMap = L.map(map.id, mapOptions);

        gViewLeaflet.connectMapEvents(leafletMap, objectReference);
        gViewLeaflet.maps[map.id] = leafletMap;
        gViewLeaflet.layers[map.id] = [];
    },
    addTilelayer: function (mapId, tileLayer, objectReference) {
        let tileLayerOptions = {
            attribution: tileLayer.attribution,
            pane: tileLayer.pane,
            // ---
            tileSize: tileLayer.tileSize ? L.point(tileLayer.tileSize.width, tileLayer.tileSize.height) : undefined,
            opacity: tileLayer.opacity,
            updateWhenZooming: tileLayer.updateWhenZooming,
            updateInterval: tileLayer.updateInterval,
            zIndex: tileLayer.zIndex,
            bounds: tileLayer.bounds && tileLayer.bounds.item1 && tileLayer.bounds.item2 ? L.latLngBounds(tileLayer.bounds.item1, tileLayer.bounds.item2) : undefined,
            // ---
            continuousWorld: true,
            minZoom: tileLayer.minimumZoom,
            maxZoom: tileLayer.maximumZoom,
            maxNativeZoom: tileLayer.maxNativeZoom ? tileLayer.maxNativeZoom : tileLayer.maximumZoom,
            subdomains: tileLayer.subdomains,
            errorTileUrl: tileLayer.errorTileUrl,
            zoomOffset: tileLayer.zoomOffset,
            // TMS
            zoomReverse: tileLayer.isZoomReversed,
            detectRetina: tileLayer.detectRetina,
            // crossOrigin
        };

        //console.log('tileLayerOptions', tileLayerOptions);
        const layer = L.tileLayer(tileLayer.urlTemplate, tileLayerOptions);

        gViewLeaflet.addLayer(mapId, layer, tileLayer.id);
    },
    addImageLayer: function (mapId, image, objectReference) {
        const layerOptions = {
            ...gViewLeaflet.createInteractiveLayer(image),
            opacity: image.opacity,
            alt: image.alt,
            crossOrigin: image.crossOrigin,
            errorOverlayUrl: image.errorOverlayUrl,
            zIndex: image.zIndex,
            className: image.className
        };


        const southWest = L.latLng(image.southWest.lat, image.southWest.lng);
        const northEast = L.latLng(image.northEast.lat, image.northEast.lng);
        const bounds = L.latLngBounds(southWest, northEast);

        const imgLayer = L.imageOverlay(image.url, bounds, layerOptions);
        gViewLeaflet.addLayer(mapId, imgLayer, image.id);
    },
    // zooms (center stays) so the map scale becomes currentScale / factor: the zoom is derived from the CRS
    // (crs.scale is proportional to pixels per map unit), not from fitting bounds. With a CRS of fixed
    // resolutions (Proj4) and roundToLevel the nearest level is taken, so the tiles are not resampled.
    zoomByScaleFactor: function (mapId, factor, roundToLevel) {
        const map = gViewLeaflet.maps[mapId];
        if (!map || !(factor > 0)) {
            return false;
        }
        const crs = map.options.crs;
        let zoom = crs.zoom(crs.scale(map.getZoom()) * factor);
        if (roundToLevel && crs.options && crs.options.resolutions) {
            zoom = Math.round(zoom);
        }
        zoom = Math.max(map.getMinZoom(), Math.min(map.getMaxZoom(), zoom));
        if (Math.abs(zoom - map.getZoom()) < 1e-6) {
            return false;  // no zoom, no zoomend event
        }
        map.setZoom(zoom);
        return true;
    },
    setLayerOpacity: function (mapId, layerId, opacity) {
        const layer = gViewLeaflet.layers[mapId]?.find(l => l.id === layerId);
        if (layer && layer.setOpacity) {
            layer.setOpacity(opacity);
        }
    },
    removeLayer: function (mapId, layerId) {
        const remainingLayers = gViewLeaflet.layers[mapId].filter((layer) => layer.id !== layerId);
        const layersToBeRemoved = gViewLeaflet.layers[mapId].filter((layer) => layer.id === layerId);
        gViewLeaflet.layers[mapId] = remainingLayers;

        layersToBeRemoved.forEach(m => m.removeFrom(maps[mapId]));
    },
    fitBounds: function (mapId, southWest, northEast, padding, maxZoom) {
        const southWestLL = L.latLng(southWest.lat, southWest.lng);
        const northEastLL = L.latLng(northEast.lat, northEast.lng);
        const mapBounds = L.latLngBounds(southWestLL, northEastLL);
        gViewLeaflet.maps[mapId].fitBounds(mapBounds, {
            padding: padding == null ? null : L.point(padding.x, padding.y),
            maxZoom: maxZoom
        });
    },
    panTo: function (mapId, latLng, animate, duration, easeLinearity, noMoveStart) {
        const pos = L.latLng(latLng.lat, latLng.lng);
        gViewLeaflet.maps[mapId].panTo(pos, {
            animate: animate,
            duration: duration,
            easeLinearity: easeLinearity,
            noMoveStart: noMoveStart
        });
    },
    getCenter: function (mapId) {
        return gViewLeaflet.maps[mapId].getCenter();
    },
    getZoom: function (mapId) {
        return gViewLeaflet.maps[mapId].getZoom();
    },
    zoomIn: function (mapId, e) {
        const map = gViewLeaflet.maps[mapId];

        if (map.getZoom() < map.getMaxZoom()) {
            map.zoomIn(map.options.zoomDelta * (e.shiftKey ? 3 : 1));
        }
    },
    zoomOut: function (mapId, e) {
        const map = gViewLeaflet.maps[mapId];

        if (map.getZoom() > map.getMinZoom()) {
            map.zoomOut(map.options.zoomDelta * (e.shiftKey ? 3 : 1));
        }
    },
    getBounds: function (mapId) {
        return gViewLeaflet.maps[mapId].getBounds();
    },
    getImageSize: function (mapId) {
        //console.log('imagesize', gViewLeaflet.maps[mapId].getSize());
        return gViewLeaflet.maps[mapId].getSize();
    },
    destroy: function (mapId) {
        const map = gViewLeaflet.maps[mapId];
        if (map) {
            map.remove();
            gViewLeaflet.maps[mapId] = null;
        }
    },
    refresh: function (mapId) {
        const map = gViewLeaflet.maps[mapId];
        if (map) {
            //console.log('refresh map');
            map.invalidateSize();
        }
    },
    updateImageLayer: function (mapId, layerId, url, southWest, northEast, imageSize) {
        const map = gViewLeaflet.maps[mapId];
        const layer = gViewLeaflet.layers[mapId].find(l => l.id === layerId);

        if (layer !== undefined) {
            //console.log('updateImageLayer', southWest, northEast, imageWidth, imageHeight);
            if (url) {
                //console.log(layer, url);
                layer.setUrl(url);
            }
            if (southWest && northEast) {
                const southWestLL = L.latLng(southWest.lat, southWest.lng);
                const northEastLL = L.latLng(northEast.lat, northEast.lng);
                const bounds = L.latLngBounds(southWestLL, northEastLL);

                layer.setBounds(bounds);

                var image = layer._image;

                if (image && imageSize && imageSize.width && imageSize.height) {
                    //console.log('imageSize', imageSize)
                    const layerBounds = new L.Bounds(
                        map.latLngToLayerPoint(southWestLL),
                        map.latLngToLayerPoint(northEastLL));

                    //console.log('bounds.min', layerBounds.min);
                    L.DomUtil.setPosition(image, layerBounds.min);
                    image.style.width = imageSize.width + 'px';
                    image.style.height = imageSize.height + 'px';
                }
            }
            
        }
    },
}

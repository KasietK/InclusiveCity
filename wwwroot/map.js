window.inclusiveCityMap = (() => {
    let map;
    let markerLayer;
    let dotNetReference;
    let markers = new Map();

    function markerIcon(index, verified, selected) {
        return L.divIcon({
            className: `map-location-pin${selected ? " selected" : ""}`,
            html: `<span>${verified ? `${index}%` : "?"}</span>`,
            iconSize: [46, 46],
            iconAnchor: [23, 23]
        });
    }

    function initialize(element, places, dotNet) {
        destroy();
        dotNetReference = dotNet;
        map = L.map(element, { scrollWheelZoom: true });
        map.setView([44.8426778, 65.5036151], 12);
        L.tileLayer("https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png", {
            maxZoom: 19,
            attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap contributors</a>'
        }).addTo(map);
        markerLayer = L.featureGroup().addTo(map);

        for (const place of places) {
            const marker = L.marker([place.latitude, place.longitude], {
                icon: markerIcon(place.index, place.featuresVerified, false)
            });
            marker.options.placeIndex = place.index;
            marker.options.featuresVerified = place.featuresVerified;
            const label = document.createElement("span");
            label.textContent = place.name;
            marker.bindTooltip(label, { direction: "top", offset: [0, -22] });
            marker.on("click", () => dotNetReference.invokeMethodAsync("SelectPlace", place.id));
            marker.addTo(markerLayer);
            markers.set(place.id, marker);
        }

        const bounds = markerLayer.getBounds();
        const initializedMap = map;
        requestAnimationFrame(() => {
            if (map !== initializedMap) {
                return;
            }
            initializedMap.invalidateSize({ pan: false });
            if (bounds.isValid()) {
                initializedMap.fitBounds(bounds, { padding: [40, 40], maxZoom: 13 });
            }
        });
    }

    function update(visibleIds, selectedId) {
        const visible = new Set(visibleIds);
        for (const [id, marker] of markers) {
            if (visible.has(id)) {
                marker.addTo(markerLayer);
            } else {
                markerLayer.removeLayer(marker);
            }
            const placeIndex = marker.options.placeIndex;
            marker.setIcon(markerIcon(placeIndex, marker.options.featuresVerified, id === selectedId));
        }
    }

    function destroy() {
        if (map) {
            map.remove();
            map = null;
        }
        markerLayer = null;
        markers = new Map();
        dotNetReference = null;
    }

    return { initialize, update, destroy };
})();

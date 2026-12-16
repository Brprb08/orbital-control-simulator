# Placement code map

- `ObjectPlacementManager`: coordinates manual, Kepler, TLE, and constellation placement.
- `PlacementSpawnBuilder`, `PlacementValidators`, `PlacementSafety`: parse inputs and validate spawn state.
- `SatelliteSpawner`, `RandomSatelliteSpawner`, `SatelliteSizing`: create satellites and batch random spawns.
- `ManualVelocity/`: pending satellite state, orbit intent, velocity staging, and launch registration.
- `../Constellations/`: constellation definitions, generated member states, metadata, and runtime registry.
- `../../Rendering/Placement/`: trajectory preview scheduling and the direction arrow.
- `../../UI/Placement/`: placement fields and panel coordination; `ManualVelocity/` contains manual velocity controls and readouts.

Manual placement follows input validation -> placeholder creation -> velocity staging and previews -> launch validation and body registration. Kepler, TLE, and constellation placement produce spawn states before creating registered satellites.

Keep Unity script `.meta` files with their scripts when moving them; their GUIDs preserve scene and prefab references.

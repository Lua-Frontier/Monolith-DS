# PlanetCities

Cities on planet surfaces, in two kinds.

<!-- LuaM-start -->
**Fixed cities** use a `wgFixedCity` prototype and a hand-made game map. Crocus
(`WGCityCrocus`, Jianghui Industrial) appears on Verda (`WGSurfaceAsclepiu`).
The planner reserves a random site before placing other POIs. A city without a
suitable site is skipped with a warning. The prototype supplies tile and entity
replacements and the entrances that connect city streets to the road network.

The POI loader merges the main map into the ground layer and the configured
`CEStationZLevels` maps into the available layers above and below it. A city's
station owns the mapped tiles on each floor. Several cities can share a layer.
`SharedStationSystem.GetOwningStation` looks up the tile under the entity on its
current grid. Spawn point selection and lightning protection use these same
boundaries. Gaps between buildings remain outside the station wherever the
source map has no tile. The loader omits the game map's job overrides. Crocus
currently has the `safe` fate and no resident roster.

Underground terrain listed in `terrain` gives way to the world's own rock.
Mapped stairwells remain open when the biome streams in. With `wg.caverns=false`,
Verda keeps the basement's underground lighting, air and stairs while skipping
the cavern gate, random mouths and cavern encounters.
<!-- LuaM-end -->

**Generated cities** will be a city boundary cut into blocks by a street grid, blocks filled wall to wall with
mapped plots, up to two floors above the street and a basement on the sewer level, and a sewer network under every
street. Only the mapping side exists so far: the plot and sewer templates, the markers the generator will read, and
a test that holds every city map to the rules below. The generator itself is not written yet.

Templates are written by `python Tools/_WG/PlanetCities/templates.py` into
`Resources/Maps/_WG/PlanetCities/Templates`; `--preview DIR` also draws them as PNGs. Copy one to start a new plot;
don't edit the templates in place, the script overwrites them.

## Plots

A plot is one building, one map file per floor, in `Resources/Maps/_WG/PlanetCities/Plots/<district>/`:
`<name>_ground.yml` (required), `<name>_upper1.yml`, `<name>_upper2.yml` and `<name>_basement.yml`. Upper floors go on
the planet's two flight layers above the ground and the basement on the cavern layer below, where the sewers are.

- **Size.** 8 to 32 tiles a side in steps of 4. The templates cover 8x8, 8x12, 12x12, 12x16, 16x16 and 16x24. Every
  floor of a plot has the same size and lines up with the ground floor.
- **Full rectangle.** Every tile of the rectangle has a floor, outside walls included. Nothing outside it.
- **Facing.** The street is south (the bottom row). The generator rotates the plot to face its street.
- **Front door.** At least one door on the bottom row of the ground floor, with a `WGCityFrontDoor` marker on the same
  tile. Storefronts can be windows and glass doors along the whole row.
- **Back door.** Optional, on the top row of the ground floor, marked `WGCityBackDoor`. Used when the plot backs onto
  an alley.
- **Shared walls.** The outside walls sit on the rectangle's edge. Neighbouring plots stand wall to wall; the
  generator keeps one wall where two meet, so don't leave the side edges open.
- **Stairs.** `WGCityStairs` marks the foot of stairs on a floor; the floor above has `WGCityStairwell` on the same
  tile, which the generator opens. The ground floor's stairs go up to `upper1`; a basement's stairs come up into the
  ground floor. Keep the tiles in front of them clear. The templates use the back-left corner for going up and the
  back-right corner for the basement.
- **Basement to sewer.** Optional: a door in a basement's outside wall marked `WGCitySewerLink` opens onto the sewer
  tunnel behind it if one runs there.
- **District.** The folder name is the district: `shops`, `homes`, `bars`, `clinics`, `police`, `industrial`,
  `warehouses`, `civic`, `lots` (empty lots, parks). The generator mixes districts by these.
- **Who's there.** Leave NPCs and loot as spawners, not placed mobs, so the generator can make a block lived-in,
  abandoned or hostile.
- **Roofs.** Every tile of every floor is roofed in the templates; keep it, it's what makes the inside indoors.

## Sewers

Sewer pieces are 8x8 cells (16x16 for a chamber) in `Resources/Maps/_WG/PlanetCities/Sewers/`, laid under the
streets and rotated to fit. A 6-wide tunnel with a two-tile channel of moving water (`CEWaterMoving`, half speed to
wade) and catwalks where it turns.

- Every opening has a `WGCitySewerLink` marker on its middle edge tile; pieces join where links meet.
- `WGCityManhole` marks a walkway tile with a ladder up to the street.
- Templates: straight, corner, tee, cross, dead end, manhole straight and a 16x16 chamber. More kinds (outfall, pump
  room, collapsed tunnel, gang den) just need the same rules.

`CityTemplateTest` checks all of this for every map under `Resources/Maps/_WG/PlanetCities`.

<!-- WOLFGATE-GENERATED START -->
<!-- Generated by python Tools/_WG/Ci/modules.py --write. Don't edit by hand. -->

## Files

### Server

- [`Content.Server/_WG/PlanetCities/WGPlanetCitiesComponent.cs`](WGPlanetCitiesComponent.cs)
- [`Content.Server/_WG/PlanetCities/WGPlanetCitySystem.cs`](WGPlanetCitySystem.cs)
- [`Content.Server/_WG/PlanetCities/WGPlanetPoiSystem.Cities.cs`](WGPlanetPoiSystem.Cities.cs)
- [`Content.Server/_WG/PlanetCities/WGPlanetPoiSystem.CityFates.cs`](WGPlanetPoiSystem.CityFates.cs)
- [`Content.Server/_WG/PlanetCities/WGPlanetPoiSystem.CityPeople.cs`](WGPlanetPoiSystem.CityPeople.cs)

### Shared

- [`Content.Shared/_WG/PlanetCities/WGFixedCityPrototype.cs`](../../../Content.Shared/_WG/PlanetCities/WGFixedCityPrototype.cs)
- [`Content.Shared/_WG/PlanetCities/WGPlanetCityGridComponent.cs`](../../../Content.Shared/_WG/PlanetCities/WGPlanetCityGridComponent.cs)

### Integration tests

- [`Content.IntegrationTests/Tests/_WG/PlanetCities/CityTemplateTest.cs`](../../../Content.IntegrationTests/Tests/_WG/PlanetCities/CityTemplateTest.cs)
- [`Content.IntegrationTests/Tests/_WG/PlanetCities/CrocusAirTest.cs`](../../../Content.IntegrationTests/Tests/_WG/PlanetCities/CrocusAirTest.cs)
- [`Content.IntegrationTests/Tests/_WG/PlanetCities/CrocusLevelsTest.cs`](../../../Content.IntegrationTests/Tests/_WG/PlanetCities/CrocusLevelsTest.cs)
- [`Content.IntegrationTests/Tests/_WG/PlanetCities/FixedCityTest.cs`](../../../Content.IntegrationTests/Tests/_WG/PlanetCities/FixedCityTest.cs)

### Prototypes

- [`Resources/Prototypes/_WG/PlanetCities/crocus.yml`](../../../Resources/Prototypes/_WG/PlanetCities/crocus.yml)
- [`Resources/Prototypes/_WG/PlanetCities/markers.yml`](../../../Resources/Prototypes/_WG/PlanetCities/markers.yml)
- [`Resources/Prototypes/_WG/PlanetCities/residents.yml`](../../../Resources/Prototypes/_WG/PlanetCities/residents.yml)
- [`Resources/Prototypes/_WG/PlanetCities/turrets.yml`](../../../Resources/Prototypes/_WG/PlanetCities/turrets.yml)

### Localization

- [`Resources/Locale/en-US/_WG/PlanetCities/cities.ftl`](../../../Resources/Locale/en-US/_WG/PlanetCities/cities.ftl)

### Maps

- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x12_basement.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x12_basement.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x12_ground.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x12_ground.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x12_upper1.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x12_upper1.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x12_upper2.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x12_upper2.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x16_basement.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x16_basement.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x16_ground.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x16_ground.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x16_upper1.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x16_upper1.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x16_upper2.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_12x16_upper2.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x16_basement.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x16_basement.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x16_ground.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x16_ground.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x16_upper1.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x16_upper1.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x16_upper2.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x16_upper2.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x24_basement.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x24_basement.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x24_ground.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x24_ground.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x24_upper1.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x24_upper1.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x24_upper2.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_16x24_upper2.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x12_basement.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x12_basement.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x12_ground.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x12_ground.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x12_upper1.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x12_upper1.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x12_upper2.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x12_upper2.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x8_basement.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x8_basement.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x8_ground.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x8_ground.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x8_upper1.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x8_upper1.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x8_upper2.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Plots/plot_8x8_upper2.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_chamber.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_chamber.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_corner.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_corner.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_cross.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_cross.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_end.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_end.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_manhole.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_manhole.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_straight.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_straight.yml)
- [`Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_tee.yml`](../../../Resources/Maps/_WG/PlanetCities/Templates/Sewers/sewer_tee.yml)

### Tools

- [`Tools/_WG/PlanetCities/templates.py`](../../../Tools/_WG/PlanetCities/templates.py)

## Non-modular edits

- [`Content.Client/_CE/ZLevels/Core/Overlays/CEZLevelShadowOverlay.cs`](../../../Content.Client/_CE/ZLevels/Core/Overlays/CEZLevelShadowOverlay.cs): a city's upper floors are buildings, roofed already, not a ship overhead.
- [`Resources/Prototypes/_Mono/Loadouts/Crocus/dockworker.yml`](../../../Resources/Prototypes/_Mono/Loadouts/Crocus/dockworker.yml): dockworkers spawn with a bag, headset, PDA, survival box and wallet
- [`Resources/Prototypes/_Mono/Roles/Jobs/Crocus/dockworker.yml`](../../../Resources/Prototypes/_Mono/Roles/Jobs/Crocus/dockworker.yml): dockworkers keep Common so they can talk to anyone

<!-- WOLFGATE-GENERATED END -->

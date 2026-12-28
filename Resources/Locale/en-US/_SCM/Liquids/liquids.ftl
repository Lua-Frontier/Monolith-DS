wg-liquids-beach = beach sand
wg-liquids-shallows = shallows
wg-liquids-sea = open water
wg-liquids-surface = Neris
# SCM-start
wg-liquids-beacon = Southeast beacon
wg-liquids-pier-note = note from the pier
wg-liquids-pier-note-content =
    Life jackets are in the crate. If the radio goes quiet, follow the pier back to shore. Head north from the clearing to the relay station.

    Bearings from the crate on the pier, clockwise from north.
    Tern pontoon, { $pontoonBearing }°, { $pontoonRange } m. We left the dive log there.
    Island refuge, { $shelterBearing }°, { $shelterRange } m.
ent-SCMNerisCoastalFishing = ripples in the shallows
    .desc = Fish and shellfish hide among the rocks.
ent-SCMNerisPier = pier decking
    .desc = A sturdy deck over the water.
ent-SCMNerisPierPatched = patched pier decking
    .desc = Rust is already creeping along the welds.
ent-SCMNerisPierStained = oil-stained pier decking
    .desc = Thick fuel oil clings to the grating.
ent-SCMNerisPierLitter = littered pier decking
    .desc = Soggy scraps of paper are all that remain of the shipping manifests.
ent-SCMNerisPierEdge = pier edge
    .desc = Yellow stripes mark the edge of the deck.
ent-SCMNerisPierFender = pier fender
    .desc = An old tire hangs over the edge of the pier.
ent-SCMNerisMarker = shore light
    .desc = A self-powered waterproof light.
ent-SCMNerisBeacon = island beacon
    .desc = Its cool beam is visible from the water at night.
ent-SCMNerisRescueCache = rescue kit
    .desc = Life jackets, a lantern and a first aid kit for oxygen deprivation.
# SCM-end
wg-liquids-seabed = Neris seabed
wg-liquids-climate = Warm freshwater seas
wg-liquids-hazard = Deep water and strong currents
wg-liquids-dive = Dive to the seabed
wg-liquids-surface-verb = Swim to the surface
wg-liquids-blocked = You can't swim through here. Look for open water.
ent-WGActionSwim = Swim
    .desc = Dive or return to the surface.
wg-liquids-dive-help = Dive to the seabed. Without air, you hold your breath until your stamina runs out.
wg-liquids-rise-help = Swim up { $depth } m to the surface. Look for open water above you.
wg-liquids-under-land = Rock overhead. Swim out from under the island to surface.
wg-liquids-shelter = Neris island refuge
wg-liquids-pontoon = Tern pontoon
wg-liquids-wreck = Sunken survey launch
# SCM-start
wg-liquids-dive-log = Pontoon dive log
wg-liquids-dive-log-content =
    Tern pontoon. Latest survey
    Bearings are clockwise from north, measured from the centre of the pontoon.

    Research station. Bearing { $stationBearing }°, distance { $stationRange } m. Depth at the station is 3 m.
    Sunken survey launch. Bearing { $wreckBearing }°, distance { $wreckRange } m. Depth in the trench is 8 m.

    Check your oxygen before diving. Save enough for the return trip.
# SCM-end
ent-WGMarineLight = marine cabin lamp
    .desc = A sealed, self-powered fixture for shore huts.
wg-liquids-sand-bed = sand shelf
wg-liquids-reef-bed = rocky reef
wg-liquids-channel-bed = submerged channel
wg-liquids-trench-bed = basalt trench
wg-liquids-island-base = island bedrock
wg-liquids-seabed-anchored = This hull is resting on the seabed. It cannot lift off.
ent-WGBilgePump = bilge pump
    .desc = Pumps floodwater overboard. Anchor it to a powered deck and seal the compartment first.
ent-WGBilgePumpMachineCircuitboard = bilge pump machine board
    .desc = A printed circuit board for a bilge pump.
wg-bilge-offline = The pump needs an anchored connection to a powered deck.
wg-bilge-running = The pump is discharging water overboard.
wg-bilge-blocked = [color=orange]The intake is obstructed.[/color]
wg-bilge-seabed = [color=orange]The intake opens onto the seabed. Lay a continuous floor inside airtight walls and anchor the pump on it.[/color]
wg-bilge-ingress = [color=orange]Water can still enter this compartment from outside.[/color]
wg-bilge-checking = The intake sensor is checking for incoming water.
wg-bilge-isolated = The intake sensor detects no open route to outside water.
wg-bilge-ready = The pump is powered and waiting for floodwater.

ent-WGLifeJacket = flotation vest
    .desc = Buoyant foam supports your head at the surface even if you pass out. Take an air supply before diving.
wg-water-reading = The water is { $depth } m deep and feels about { $temperature } °C.
wg-water-east = The current pulls east.
wg-water-west = The current pulls west.
wg-water-north = The current pulls north.
wg-water-south = The current pulls south.
wg-water-contaminated = [color=yellow]The liquid around you contains more than water.[/color]
wg-hull-monitor = Bilge alarm
wg-hull-leak = Water ingress detected. Hull flooded to { $percent }%. Seal the breach.
wg-hull-danger = Hull flooded to { $percent }%. Start the pumps and seal open compartments.
wg-hull-sinking = Hull flooded to { $percent }%. Loss of buoyancy imminent!
wg-liquids-habitat = Neris benthic research station
wg-liquids-gather = Gather seabed specimen
wg-liquids-lift-blocked = Move closed, unoccupied cargo onto the seabed under open water.
wg-liquids-deflate = Cut away lift bag
ent-WGReefSample = reef coral sample
    .desc = A fragile branch of fan coral collected from the reef.
ent-WGLiftBag = salvage lift bag
    .desc = Fasten this single-use gas bag to a loose item or closed crate on the seabed to float it to the surface. Cut the bag away once on deck.
wg-liquids-bag-attached = An inflated lift bag holds it afloat. Cut it away on dry ground.

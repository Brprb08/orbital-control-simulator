# Orbital Control Simulator in flight

[Home](../README.md) · [Try these in the sandbox](User-Guide.md)

These are 1920 × 1080 captures from the Unity scene. The fleet and transfer examples use custom starting conditions. Open any image for the full-size view.

## Six planes over Africa

![Illuminated Earth and six orbital planes](screenshots/atlas-over-africa.png)

The blue lines are the six orbital planes of Atlas, with eight satellites per plane. The HUD is hidden here. The day–night boundary cuts across the Indian Ocean.

## Earth view

![Atlas selected in Earth view with the compact HUD](screenshots/earth-view.png)

The same constellation from the other side of the Atlantic. Look at perigee and apogee along the bottom. The small difference between them is deliberate. This setup has an eccentricity of 0.02.

## Two burns

![A second prograde burn being edited after the first has been placed](screenshots/maneuver-queue.png)

The first burn is locked in. The second is still a draft. The gold line updates as you move the node, and the panel on the left shows what the second burn adds.

## Rendezvous

![Kestrel's proposed transfer to Relay with two burns and a predicted pass](screenshots/rendezvous.png)

Kestrel and Relay start on different orbits. Here the planner has the clock held for review. Check the predicted separation **and** relative speed before starting the plan.

## A Little Higher

![Mission target ring and burn preview from the first flight on Easy](screenshots/a-little-higher.png)

The starting orbit is 400 km. A nine-second prograde burn puts the predicted apogee at about 958 km, just inside the 1,000 ± 50 km target. The preview looks good. You still have to fly it.

## Ground track

![Selected Atlas satellite, its ground track and five ground stations](screenshots/ground-track.png)

The gold marker is the selected spacecraft. Follow the solid line toward the next pass. The five stations share the map with the 48 Atlas satellites and five spacecraft already in the sandbox.

## Coverage over six hours

![Coverage heatmap, station links and six-hour analysis panel](screenshots/coverage-analysis.png)

Same fleet, different question. The colors show how many links are available at each location right now. The panel on the left samples the next six hours. Change the minimum elevation and watch what happens to the gaps.
